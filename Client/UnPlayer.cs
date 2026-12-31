using System;
using System.Collections.Generic;
using EFT;
using EFT.Interactive;
using UnityEngine;

namespace UntarControl.Client;

// what UNTAR thinks of one player and what it does about it. runs where the bots are, whoever's pc that is
internal sealed partial class UnPlayer
{
    private enum Standing { Neutral, Investigated, Enemy }

    private const float StartGrace = 20f, FightMemory = 15f;
    private const string ExitCheck = "Exit check";

    internal readonly PlayerEnd End;
    private readonly UnRaid _raid;
    private readonly Player _me;
    private readonly KillJudge _judge = new();
    private readonly Warnings _warnings = new();
    private readonly Checkpoint _checkpoint;
    private readonly Parts _parts = new();
    private readonly MapZones _zones;
    private readonly List<Zone> _sealed;
    private readonly HashSet<string> _sealsSeen = [], _opened = [];
    // bots whose squad is out for him
    private readonly HashSet<IntPtr> _hostile = [];
    private readonly float _started = Time.time;

    private Standing _standing;
    private bool _unjustified;
    private float _verdictAt, _lastFight = -100f, _postSince, _stillSince, _sprintSince = -1f, _forgivingUntil, _nextOrder;
    private bool _zonesChecked, _shotFired;
    private (BotOwner Soldier, float Until, bool Down) _airShot;
    private BotOwner _stopped;
    private bool _crowded;
    private (BotOwner Soldier, float Until, bool Shown) _signal;
    private Player _warner;
    private float _distractedAt = -100f;
    private Vector3 _wasAt;
    private float _wasThen, _cameCloser, _nextPassing;
    private ExfiltrationPoint _heldAt;
    private float _heldFor, _nextHeldNote, _guardLeft = float.MaxValue;

    internal UnPlayer(UnRaid raid, Player me, PlayerEnd end)
    {
        _raid = raid;
        _me = me;
        End = end;
        _zones = raid.Zones;
        // the rest of the map's areas go off once for everyone
        _sealed = [.. _zones.Sealed];
        _checkpoint = new Checkpoint(this);
    }

    internal Player Me => _me;
    internal bool IsHere => _me && _me.HealthController.IsAlive;
    internal bool IsEnemy => _standing == Standing.Enemy;
    internal bool IsMe(IPlayer someone) => someone != null && someone.Pointer == _me.Pointer;
    private bool HasRadio => Radio.IsEquipped(_me);

    internal void Forgive()
    {
        End.ShutExits(false);
        SetSquads(false);
    }

    // out of the raid, but the others play on: nobody stands around waiting for him
    internal void Leave(float now)
    {
        if (_checkpoint.Busy) _checkpoint.End(now);
        Watch(null);
    }

    internal bool IsDealingWith(BotOwner soldier) =>
        _checkpoint.IsChecking(soldier) || _stopped == soldier || _airShot.Soldier == soldier || _signal.Soldier == soldier && Time.time < _signal.Until;

    // a soldier talks to him: his own voice from where he stands, and over the radio for anyone who carries one
    internal void Order(Player soldier, UnLine line)
    {
        // the last word always gets out
        if (Time.time < _nextOrder && line is not (UnLine.NonCompliance or UnLine.CheckpointBreach)) return;
        int recording = Voice.Say(soldier, line);
        if (recording < 0) return;
        _nextOrder = Time.time + 2f;
        if (HasRadio) End.Relay(soldier, line, recording);
    }

    internal void OnShot() => _shotFired = true;

    internal void OnSeenBy(BotsGroup squad, IPlayer enemy)
    {
        if (IsMe(enemy)) _judge.Noticed(squad);
    }

    // he hit someone
    internal void OnHit(Tracked bot)
    {
        if (UnRoles.Contains(bot.Role))
        {
            BecomeEnemy("You attacked a UN soldier.");
            return;
        }
        if (_zones.InCheckpoint(bot.Player.Position) && !_judge.IsJustified(bot.Role, bot.Group, _hostile.Contains(bot.Player.Pointer)))
        {
            BecomeEnemy("You attacked someone inside a UN checkpoint.");
            return;
        }
        _judge.Hit(bot.Group);
        if (KillJudge.IsUntarsEnemy(bot.Role)) _lastFight = Time.time;
    }

    // someone else's property: a soldier close by sees it, otherwise it comes down to luck
    internal void OnLoot(string box, float luck)
    {
        const float close = 30f;
        if (_standing == Standing.Enemy) return;
        foreach (var bot in _raid.Bots.Values)
        {
            if (!UnRoles.Contains(bot.Role) || !bot.Player || !bot.Player.HealthController.IsAlive || Vector3.Distance(bot.Player.Position, _me.Position) > close) continue;
            Plugin.Logger.LogInfo($"Opened a UN container {Vector3.Distance(bot.Player.Position, _me.Position):0} m from a UN soldier.");
            End.ReportHostile();
            BecomeEnemy("A UN soldier caught you opening a UN container.");
            return;
        }
        if (!_opened.Add(box)) return;
        float chance = Plugin.LootRisk.Value * luck;
        bool noticed = UnityEngine.Random.Range(0f, 100f) < chance;
        Plugin.Logger.LogInfo($"Opened a UN container with no soldier around, {chance:0} % risk: {(noticed ? "noticed" : "unnoticed")}.");
        if (!noticed)
        {
            End.Show("Nobody noticed you opening the UN container.");
            return;
        }
        End.ReportHostile();
        BecomeEnemy("UNTAR found out that you opened one of its containers.");
    }

    internal void Look(Tracked bot, float now)
    {
        if (bot.Group.IsEnemy(_me.Cast<IPlayer>())) _hostile.Add(bot.Player.Pointer);
        else _hostile.Remove(bot.Player.Pointer);
        if (!IsMe(bot.Owner.Memory?.GoalEnemy?.Person)) return;
        _judge.Noticed(bot.Group);
        _lastFight = now;
    }

    internal void Forget(IntPtr bot) => _hostile.Remove(bot);

    internal bool IsAttackedBy(Tracked pmc) => _judge.IsOutlaw(pmc.Role, pmc.Group, _hostile.Contains(pmc.Player.Pointer));

    internal void Frame(float now) => _parts.Run("Warning shot", () => FireInTheAir(now));

    internal void Tick(float now)
    {
#if TESTING
        if (End is LocalEnd) _parts.Run("Test", () => Test(now));
#endif
        _parts.Run("UN areas", () => CheckZones(now));
        if (_standing == Standing.Investigated && now >= _verdictAt) GiveVerdict();
        if (_standing == Standing.Neutral && now - _started > StartGrace)
        {
            NoticeOwnHostility(now);
            if (_standing == Standing.Neutral && Plugin.Warnings.Value) _parts.Run("Warnings", () => Warn(now));
        }
        _shotFired = false;
        _parts.Run(ExitCheck, () => HoldExit(now));
        if (_standing != Standing.Neutral)
        {
            SetSquads(true);
            if (_checkpoint.Busy) _parts.Run("Inspection", () => _checkpoint.End(now));
            if (_stopped) _parts.Run("Warnings", () => Watch(null));
        }
        _parts.Run("Inspection", () => _checkpoint.Tick(now));
        if (_standing == Standing.Enemy && Plugin.QrfHunts.Value) _raid.SendTeam(_me, now);
    }

    // asked when he steps into a UN exit
    internal bool MustWait(ExfiltrationPoint exit)
    {
        if (!NeedsClearance(exit)) return false;
        _heldAt = exit;
        return true;
    }

    internal void OnKill(Tracked bot, float now)
    {
        if (_standing == Standing.Enemy) return;
        if (UnRoles.Contains(bot.Role))
        {
            BecomeEnemy("You killed a UN soldier.");
            return;
        }
        if (!HasRadio)
        {
            BecomeEnemy("You killed someone without a UN radio to answer for it.");
            return;
        }

        bool justified = _judge.IsJustified(bot.Role, bot.Group, _hostile.Contains(bot.Player.Pointer));
        Plugin.Logger.LogInfo($"Kill of {bot.Role}: {(justified ? "justified" : "not justified")}.");
        if (Plugin.Witnesses.Value && IsWitnessed(bot))
        {
            JudgeSeenKill(justified);
            return;
        }
        _unjustified |= !justified;
        bool first = _standing == Standing.Neutral;
        _standing = Standing.Investigated;
        _verdictAt = Math.Max(_verdictAt, now + Plugin.KillCheck.Value);
        End.Report(first ? UnLine.CheckStart : UnLine.CheckMore);
        End.Show(first ? "UNTAR is investigating your kill. Until they finish you count as hostile." : "UNTAR is adding another kill to its investigation.", true);
        SetSquads(true);
        End.ShutExits(true);
    }

    // no need to look into what a soldier saw himself
    private void JudgeSeenKill(bool justified)
    {
        if (!justified)
        {
            End.Report(UnLine.CheckRejected);
            BecomeEnemy("UNTAR saw you kill someone who was no threat to you.");
            return;
        }
        _forgivingUntil = Time.time + 5f;
        // an older kill may still be under investigation, this one just doesnt add to it
        if (_standing != Standing.Neutral) return;
        End.Report(UnLine.CheckConfirmed);
        End.Show("UNTAR saw it. The kill was justified.");
    }

    private bool IsWitnessed(Tracked victim)
    {
        const float close = 30f, inSight = 120f;
        var at = victim.Player.Position;
        foreach (var bot in _raid.Bots.Values)
        {
            if (!UnRoles.Contains(bot.Role) || !bot.Player || !bot.Player.HealthController.IsAlive) continue;
            float toVictim = Vector3.Distance(bot.Player.Position, at), toMe = Vector3.Distance(bot.Player.Position, _me.Position);
            bool seen = Mathf.Min(toVictim, toMe) < close
                || (toVictim < inSight && !Physics.Linecast(Chest(bot.Player), at + Vector3.up * 0.5f, LayersThatHide))
                || (toMe < inSight && !Physics.Linecast(Chest(bot.Player), Chest(_me), LayersThatHide));
            if (!seen) continue;
            Plugin.Logger.LogInfo($"Seen by a UN soldier, {toVictim:0} m from the victim and {toMe:0} m from the player.");
            return true;
        }
        return false;
    }

    private void GiveVerdict()
    {
        if (_unjustified)
        {
            End.Report(UnLine.CheckRejected);
            BecomeEnemy("UNTAR found your kill was not self-defense.");
            return;
        }
        _standing = Standing.Neutral;
        _forgivingUntil = Time.time + 5f;
        SetSquads(false);
        End.ShutExits(false);
        End.Report(UnLine.CheckConfirmed);
        End.Show("UNTAR has cleared you. The kill was justified.");
        Plugin.Logger.LogInfo("Investigation over: cleared.");
    }

    private void BecomeEnemy(string why)
    {
        if (_standing == Standing.Enemy) return;
        _standing = Standing.Enemy;
        _raid.HoldTeams(30f);
        // let go of the one who gave the warning first, or he turns his back on the player again
        Watch(null);
        SetSquads(true);
        Point();
        End.ShutExits(true);
        if (_zones.InCheckpoint(_me.Position)) _raid.Duties.CallHelp(_me.Position, _me, null, Time.time);
        End.Show(why + " You are hostile to UNTAR for the rest of this raid, and its exits are closed to you.", true);
        Plugin.Logger.LogInfo($"Hostile to UNTAR: {why}");
    }

    // an enemy is only a name to them until they happen to see him, so they walked on with him right next to them.
    // one soldier with the player in the open is enough for his whole squad
    private void Point()
    {
        const float inSight = 80f;
        var me = _me.Cast<IPlayer>();
        var near = new List<Tracked>();
        var told = new HashSet<IntPtr>();
        foreach (var bot in _raid.Bots.Values)
        {
            if (bot.Group == null || !bot.Owner || !UnRoles.Contains(bot.Role) || !bot.Player.HealthController.IsAlive) continue;
            if (Vector3.Distance(bot.Player.Position, _me.Position) > inSight) continue;
            near.Add(bot);
            if (told.Contains(bot.Squad) || Physics.Linecast(Chest(bot.Player), Chest(_me), LayersThatHide)) continue;
            told.Add(bot.Squad);
            bot.Group.ReportAboutEnemy(me, EEnemyPartVisibleType.Sence, bot.Owner);
        }
        foreach (var bot in near)
        {
            if (!told.Contains(bot.Squad)) continue;
            OtherMods.PointOut(bot.Owner, me);
            bot.Owner.Steering.LookToPoint(Chest(_me));
        }
    }

    // the soldiers' own rules can turn on the player too. one squad's enemy is everyone's enemy
    private void NoticeOwnHostility(float now)
    {
        foreach (var bot in _raid.Bots.Values)
        {
            if (bot.Group == null || !UnRoles.Contains(bot.Role) || !bot.Group.IsEnemy(_me.Cast<IPlayer>())) continue;
            if (now < _forgivingUntil)
            {
                SetSquads(false);
                return;
            }
            var why = bot.Group.BotGroupHostility.InnerHostilityData;
            bool warned = why.EnemiesByWarn.Contains(_me.Id), hit = why.EnemiesByHit.Contains(_me.Id), witness = why.BotKillersByWitness.Contains(_me.Id);
            Plugin.Logger.LogInfo($"A UN squad turned hostile by itself (warned {warned}, hit {hit}, witness {witness}).");
            // kills are judged here, a soldier who saw one doesnt get to decide
            if (witness && !warned && !hit) SetSquads(false);
            else BecomeEnemy(hit ? "You attacked a UN soldier." : warned ? "You ignored a UN soldier's warning." : "UN soldiers consider you a threat.");
            return;
        }
    }

    private void SetSquads(bool hostile)
    {
        int id = _me.Id;
        var done = new HashSet<IntPtr>();
        foreach (var bot in _raid.Bots.Values)
        {
            if (bot.Group == null || !UnRoles.Contains(bot.Role) || !done.Add(bot.Squad)) continue;
            var rules = bot.Group.BotGroupHostility;
            var lists = rules.InnerHostilityData;
            if (hostile)
            {
                if (!lists.EnemiesByWarn.Add(id)) continue;
            }
            else
            {
                foreach (var list in new[] { lists.EnemiesByWarn, lists.EnemiesByHit, lists.BotKillersByWitness, lists.EnemiesByMarkOfUnknownDistance, lists.EnemiesByFollowGetHit })
                    list?.Remove(id);
            }
            rules.UpdateHostilityStatusForAllPlayers();
            if (hostile) continue;
            // a soldier keeps shooting at whoever he still remembers
            var me = _me.Cast<IPlayer>();
            for (int i = 0; i < bot.Group.MembersCount; i++) bot.Group.Member(i)?.Memory?.DeleteInfoAboutEnemy(me);
            if (!OtherMods.HasSain) continue;
            foreach (var soldier in _raid.Bots.Values)
                if (soldier.Squad == bot.Squad && soldier.Owner) OtherMods.Forget(soldier.Owner, me);
        }
    }

    private void CheckZones(float now)
    {
        var at = _me.Position + Vector3.up * 0.9f;
        if (!_zonesChecked)
        {
            // whoever spawns inside a zone never chose to walk in
            _zonesChecked = true;
            foreach (var zones in new[] { _sealed, _zones.Mortar, _zones.Reaction }) zones.RemoveAll(z => z.Contains(at, 1f, 1f));
        }

        // no tape on this client's doors, so say it before someone walks in
        for (int i = _sealed.Count - 1; i >= 0; i--)
        {
            var zone = _sealed[i];
            if (!zone.Contains(at))
            {
                if (_standing != Standing.Enemy && zone.Contains(at, 5f, 0.5f) && _sealsSeen.Add(zone.Id))
                    End.Show("Sealed UN area. Going in makes you hostile to UNTAR and may bring their reaction force.", true);
                continue;
            }
            _sealed.RemoveAt(i);
            if (_standing == Standing.Enemy) continue;
            End.ReportHostile();
            BecomeEnemy("You entered a sealed UN area.");
        }

        for (int i = _zones.Reaction.Count - 1; i >= 0; i--)
        {
            var zone = _zones.Reaction[i];
            if (!zone.Contains(at)) continue;
            _zones.Reaction.RemoveAt(i);
            _raid.CallTeam(zone.Call, _me, new Vector3(zone.Center[0], zone.Center[1], zone.Center[2]));
        }

        for (int i = _zones.Mortar.Count - 1; i >= 0; i--)
        {
            var zone = _zones.Mortar[i];
            if (!zone.Contains(at)) continue;
            _zones.Mortar.RemoveAt(i);
            if (Plugin.Mortars.Value && UnityEngine.Random.Range(0f, 100f) < zone.Chance) _raid.ShellAt(_me, zone, now + UnityEngine.Random.Range(zone.Delay[0], zone.Delay[1]));
        }
    }

    private void Warn(float now)
    {
        var soldier = FindNearest(50f, out float distance);
        // whoever is in a fight has other things to do
        if (soldier?.Owner && soldier.Owner.Memory.HaveEnemy) (soldier, _distractedAt) = (null, now);
        var guard = soldier?.Player;
        bool atPost = soldier?.Role == UnRoles.Security && (_zones.Checkpoints.Count > 0 ? _zones.InCheckpoint(_me.Position) : distance < 20f);
        bool fighting = now - _lastFight < FightMemory;
        bool aiming = !fighting && _me.HandsController && _me.HandsController.IsAiming;
        // at a post nobody raises a gun, elsewhere only the one looking down the barrel minds
        var target = !aiming ? null : atPost ? guard : AimedAt(40f);
        bool radio = HasRadio;

        if (atPost && radio && !fighting && distance < 30f && Plugin.Inspections.Value && !_raid.IsTaken(soldier.Owner, this)) _checkpoint.Begin(soldier.Owner, now);

        var step = _me.Position - _wasAt;
        step.y = 0f;
        if (step.magnitude > 0.3f * (now - _wasThen)) _stillSince = now;
        // waiting for the soldier or for the exit is not loitering
        if (!atPost || fighting || _checkpoint.Busy || End.WaitsAt || now - _wasThen > 2f) _postSince = _stillSince = now;
        // the guard comes right up to the player for a check, and standing there afterwards isn't crowding him
        if (_checkpoint.Busy) _cameCloser = 0f;

        bool sprinting = atPost && !fighting && _me.IsSprintEnabled;
        if (!sprinting) _sprintSince = -1f;
        else if (_sprintSince < 0f)
        {
            _sprintSince = now;
            if (!radio) Order(guard, UnLine.SlowDown);
        }
        bool ran = sprinting && now - _sprintSince >= 0.5f;
        if (ran && !radio)
        {
            Order(guard, UnLine.CheckpointBreach);
            BecomeEnemy("You ran through a UN checkpoint without a UN radio.");
            return;
        }

        Judge(Offence.Shooting, guard && !fighting && _shotFired, guard, UnLine.CeaseFire, UnLine.CeaseFire, "Cease fire! You are shooting near UN soldiers.", now);
        Judge(Offence.Aiming, target, target, UnLine.StopAiming, UnLine.StopAiming, atPost ? "Lower your weapon. No aiming at a UN checkpoint." : "Stop aiming at UN soldiers.", now);
        Judge(Offence.NoRadio, atPost && !fighting && !radio, guard, UnLine.Unauthorized, UnLine.LeaveArea, "You have no UN radio on you. Leave the checkpoint.", now);
        Judge(Offence.Running, ran, guard, UnLine.NoRunning, UnLine.NoRunning, "No running at a UN checkpoint.", now);
        // a wider way out than in, or standing on the edge would warn over and over
        float room = soldier?.Role == UnRoles.Security ? 3f : 10f;
        bool close = guard && !fighting && !_checkpoint.Busy && !End.WaitsAt && distance < (_crowded ? room * 1.3f : room);
        bool crowding = _crowded = CameCloser(guard, now) && close;
        // the patrol came to the player. they say it once and walk on by
        if (close && !crowding && !atPost && _standing == Standing.Neutral && now > _nextPassing)
        {
            Order(guard, UnLine.BackOff);
            _nextPassing = now + 60f;
        }
        (_wasAt, _wasThen) = (_me.Position, now);
        Judge(Offence.TooClose, crowding, guard, UnLine.BackOff, UnLine.BackOff, "Back off. You are too close to a UN soldier.", now);
        Judge(Offence.Lingering, atPost && radio && (now - _stillSince > 15f || now - _postSince > 60f), guard, UnLine.GoForward, UnLine.GoForward, "Move along. Do not linger at a UN checkpoint.", now);

        bool signals = now < _signal.Until && _signal.Soldier && !_signal.Soldier.IsDead;
        if (signals && !_signal.Shown && Gestures.Faces(_signal.Soldier, _me))
        {
            Gestures.Show(_signal.Soldier, Gestures.Stop);
            _signal.Shown = true;
        }
        Watch(_standing != Standing.Neutral ? null : signals && !_checkpoint.IsChecking(_signal.Soldier) ? _signal.Soldier : crowding ? soldier.Owner : null);
    }

    // without a living guard at the post there is nobody to ask
    private bool NeedsClearance(ExfiltrationPoint exit)
    {
        if (!Plugin.Inspections.Value || _checkpoint.Cleared || _parts.IsOff(ExitCheck)) return false;
        foreach (var zone in _zones.Checkpoints)
            if (zone.Contains(exit.transform.position, 5f, 5f)) return _raid.Duties.IsManned(zone) || FindGuard(60f) != null;
        return false;
    }

    private void HoldExit(float now)
    {
        if (!_heldAt) return;
        var exit = End.WaitsAt;
        bool gone = !exit || exit.Pointer != _heldAt.Pointer;
        if (gone || !NeedsClearance(exit))
        {
            _heldAt = null;
            (_heldFor, _guardLeft) = (0f, float.MaxValue);
            if (!gone) End.Proceed(exit);
            return;
        }
        if (_standing != Standing.Neutral) return;

        if (now > _nextHeldNote)
        {
            End.Show("This exit stays shut until a UN soldier has checked you. Stand still and wait for him.", true);
            _nextHeldNote = now + 20f;
        }
        if (!_checkpoint.Busy) _checkpoint.Begin(FindGuard(50f, true)?.Owner, now, true);

        // guards that never make it must not cost anyone the raid. one who is on his way does count
        var nearest = FindGuard(float.MaxValue);
        float left = nearest == null ? float.MaxValue : Vector3.Distance(nearest.Player.Position, _me.Position);
        if (left < _guardLeft - 2f) (_guardLeft, _heldFor) = (left, 0f);
        else if (_checkpoint.StandsStill) _heldFor += UnRaid.TickTime;
        if (_heldFor > 90f) _checkpoint.Clear(now, "No UN soldier could get to you. You may pass.");
    }

    private Tracked FindGuard(float reach, bool free = false)
    {
        Tracked best = null;
        foreach (var bot in _raid.Bots.Values)
        {
            if (bot.Role != UnRoles.Security || !bot.Owner || bot.Owner.IsDead || bot.Owner.Memory.HaveEnemy || free && _raid.IsTaken(bot.Owner, this)) continue;
            float d = Vector3.Distance(bot.Player.Position, _me.Position);
            if (d < reach) (best, reach) = (bot, d);
        }
        return best;
    }

    private void Judge(Offence offence, bool active, Player guard, UnLine line, UnLine again, string text, float now)
    {
        if (_standing != Standing.Neutral) return;
        switch (_warnings.Check(offence, active, now))
        {
            case Warnings.Verdict.Warn:
                _warner = guard;
                Signal(guard, now);
                Order(guard, line);
                End.Show(text, true);
                break;
            case Warnings.Verdict.Repeat:
                Order(guard, again);
                break;
            case Warnings.Verdict.WarningShot:
                // both hands on the gun this time
                Signal(guard, now, true);
                _airShot = (_signal.Soldier, now + 3.5f, false);
                Order(guard, UnLine.Warning);
                End.Show("Last warning. " + text, true);
                break;
            case Warnings.Verdict.Obeyed:
                // nobody is aimed at or too close any more, so it's up to the one who gave the order
                // unless he only stopped looking because of a fight
                if (now - _distractedAt > 3f) Order(_warner, UnLine.Compliance);
                break;
            case Warnings.Verdict.Ignored:
                Order(guard, UnLine.NonCompliance);
                BecomeEnemy("You ignored a UN soldier's warning.");
                break;
        }
    }

    // one round over the player's head, as soon as the barrel points well above everyone
    private void FireInTheAir(float now)
    {
        var (soldier, until, down) = _airShot;
        if (!soldier) return;
        var gun = soldier.IsDead ? null : soldier.GetPlayer.HandsController?.TryCast<Player.FirearmController>();
        if (down || !gun || now > until || soldier.Memory.HaveEnemy)
        {
            if (gun && down) gun.SetTriggerPressed(false);
#if TESTING
            Plugin.Logger.LogInfo($"[test] #{soldier.Id} warning shot {(down ? "fired" : $"not fired, gun {(bool)gun}, barrel {(gun ? gun.WeaponDirection.ToString() : "-")}")}");
#endif
            _airShot = default;
            return;
        }
        var way = _me.Position - soldier.Position;
        way.y = 0f;
        soldier.Steering.LookToPoint(soldier.Position + way.normalized * 5f + Vector3.up * 10f);
        if (gun.WeaponDirection.y < 0.5f) return;
        gun.SetTriggerPressed(true);
        _airShot.Down = true;
    }

    // how much of the way between them did the player walk himself. fades, or an old approach would count forever
    private bool CameCloser(Player guard, float now)
    {
        if (_wasThen <= 0f) return false;
        float step = guard ? Vector3.Distance(_wasAt, guard.Position) - Vector3.Distance(_me.Position, guard.Position) : -6f;
        _cameCloser = Mathf.Clamp(_cameCloser + step - 0.1f * (now - _wasThen), 0f, 6f);
        return _cameCloser > 1.5f;
    }

    // the patrol stops and one soldier faces the player until there is room again
    private void Watch(BotOwner soldier)
    {
        if (soldier && _raid.IsTaken(soldier, this)) soldier = null;
        if (_stopped && _stopped != soldier)
        {
            if (!_stopped.IsDead) _stopped.Steering?.LookToMovingDirection();
            foreach (var other in SquadOf(_stopped)) other.PatrollingData?.Unpause();
            _stopped = null;
        }
        if (!soldier || soldier.IsDead || soldier.Memory.HaveEnemy) return;
        bool first = !_stopped;
        _stopped = soldier;
        foreach (var other in SquadOf(soldier))
        {
            if (first) other.PatrollingData?.Pause();
            // followers dont look at their own patrol state
            if (other.BotFollower.HaveBoss) other.BotFollower.PatrolDataFollower?.StopFor(1f);
            other.StopMove();
            // the leader's patrol code unpauses itself, his legs dont
            other.Mover.MovementPause(1f, false);
        }
        if (_airShot.Soldier != soldier) soldier.Steering.LookToPoint(Chest(_me));
    }

    private IEnumerable<BotOwner> SquadOf(BotOwner soldier)
    {
        if (soldier.BotsGroup == null) yield break;
        var squad = soldier.BotsGroup.Pointer;
        foreach (var bot in _raid.Bots.Values)
            if (bot.Squad == squad && bot.Owner && !bot.Owner.IsDead) yield return bot.Owner;
    }

    // a soldier behind a wall sees nothing
    private Tracked FindNearest(float reach, out float distance)
    {
        Tracked best = null;
        distance = reach;
        foreach (var bot in _raid.Bots.Values)
        {
            if (bot.Role == UnRoles.Qrf || !UnRoles.Contains(bot.Role)) continue;
            float d = Vector3.Distance(bot.Player.Position, _me.Position);
            if (d >= distance || Physics.Linecast(Chest(bot.Player), Chest(_me), LayersThatHide)) continue;
            best = bot;
            distance = d;
        }
        return best;
    }

    private Player AimedAt(float reach)
    {
        foreach (var bot in _raid.Bots.Values)
        {
            if (!UnRoles.Contains(bot.Role) || !bot.Player) continue;
            var way = Chest(bot.Player) - Chest(_me);
            if (way.sqrMagnitude < reach * reach && Vector3.Angle(_me.LookDirection, way) < 6f && CanSee(bot.Player, _me)) return bot.Player;
        }
        return null;
    }

    // he stops, turns to the player and raises a fist
    private void Signal(Player guard, float now, bool noHands = false)
    {
        var soldier = guard ? guard.AIData?.BotOwner : null;
        _signal = (soldier && _raid.IsTaken(soldier, this) ? null : soldier, now + 3.5f, noHands);
    }

    internal static bool CanSee(Player from, Player to) => from && to && !Physics.Linecast(Chest(from), Chest(to), LayersThatHide);

    private static readonly int LayersThatHide = LayerMask.GetMask("HighPolyCollider", "Terrain");
    private static Vector3 Chest(Player player) => player.Position + Vector3.up * 1.3f;
}
