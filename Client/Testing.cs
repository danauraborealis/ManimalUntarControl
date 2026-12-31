#if TESTING
using System;
using System.IO;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.AI;

namespace UntarControl.Client;

// only in builds made with -p:Testing=true. takes commands from the file named in UNTAR_TEST
internal sealed partial class UnPlayer
{
    private static readonly string CommandFile = Environment.GetEnvironmentVariable("UNTAR_TEST");
    private Standing _shown = (Standing)(-1);
    private Tracked _watched;
    private float _nextWatch, _sprintUntil;

    private void Test(float now)
    {
        if (_shown != _standing) Log($"standing {_standing}");
        _shown = _standing;
        if (_watched != null && now > _nextWatch && _watched.Player)
        {
            _nextWatch = now + 1f;
            Log("watch " + Describe(_watched));
        }
        PerkWatch(now);
        if (now < _sprintUntil && !_me.IsSprintEnabled) _me.EnableSprint(true);
        if (_target != null)
        {
            if (now < _fireUntil && _target.Player && _target.Player.HealthController.IsAlive) Face(_atHead ? _target.Player.PlayerBones.Head.position : _target.Player.PlayerBones.Spine3.position);
            else { _me.HandsController.TryCast<Player.FirearmController>()?.SetTriggerPressed(false); _target = null; Log("stopped firing"); }
        }
        if (string.IsNullOrEmpty(CommandFile) || !File.Exists(CommandFile)) return;
        var lines = File.ReadAllLines(CommandFile);
        File.Delete(CommandFile);
        foreach (string line in lines)
            try { Run(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)); }
            catch (Exception e) { Log($"{line}: {e.Message}"); }
    }

    private Tracked _target;
    private float _fireUntil;
    private bool _atHead;

    private void Run(string[] a)
    {
        if (a.Length == 0) return;
        Log("> " + string.Join(' ', a));
        switch (a[0])
        {
            case "list":
                foreach (var b in _raid.Bots.Values.OrderBy(b => b.Role).ThenBy(Distance).ToArray())
                    if (a.Length < 2 || NameOf(b.Role).Contains(a[1], StringComparison.OrdinalIgnoreCase)) try { Log(Describe(b)); } catch { Log($"{NameOf(b.Role)} #{b.Player.Id} not ready"); }
                break;
            case "sprint":
                _sprintUntil = Time.time + float.Parse(a[1]);
                break;
            case "aim":
                _me.HandsController.TryCast<Player.FirearmController>()?.SetAim(a[1] == "on");
                break;
            case "reset":
                _standing = Standing.Neutral;
                _unjustified = false;
                _warnings.Forget();
                Forgive();
                break;
            case "god":
                _me.ActiveHealthController.SetDamageCoeff(a.Length > 1 ? float.Parse(a[1]) : 0f);
                break;
            case "get":
                foreach (var b in a[1] == "me" ? [null] : _raid.Bots.Values.Where(b => NameOf(b.Role).Contains(a[1], StringComparison.OrdinalIgnoreCase) || "#" + b.Player.Id == a[1]).ToArray())
                    foreach (string path in a.Skip(2))
                        Log($"{(b == null ? "me" : $"{NameOf(b.Role)} #{b.Player.Id}")} {path} = {Read(b == null ? _me : b.Owner, path)}");
                break;
            case "odds":
                foreach (var b in _raid.Bots.Values)
                {
                    if (b.Role is not (WildSpawnType.pmcUSEC or WildSpawnType.pmcBEAR) || b.Group == null) continue;
                    var h = b.Group.BotGroupHostility.InnerHostilityData;
                    Log($"{b.Role} #{b.Player.Id} seed {h.Seed} roll {SquadOddsPatch.Roll(h)} chance {h.UsecEnemyChance}/{h.BearEnemyChance} backend {h.BackendUsecBehaviour} default {h.DefaultUsecBehaviour} enemy {b.Group.IsEnemy(_me.Cast<IPlayer>())} hit {h.EnemiesByHit.Contains(_me.Id)} pair {h.EnemiesByPairLogic.Contains(_me.Id)} last {(b.Group.BotGroupHostility.LastHostilityStatus.TryGetValue(_me.Id, out var st) ? st.ToString() : "-")}");
                }
                break;
            case "duties":
                foreach (string text in _raid.Duties.Describe()) Log(text);
                break;
            case "kill":
                // as if the player had shot him
                var victim = Find(a[1]);
                if (victim == null) { Log("nobody"); break; }
                victim.Player.LastAggressor = _me.Cast<IPlayer>();
                victim.Player.KillMe(EBodyPartColliderType.HeadCommon, 10000f);
                victim.Player.LastAggressor = _me.Cast<IPlayer>();
                Log($"killed {Describe(victim)} by {victim.Player.LastAggressor?.Profile?.Nickname}");
                break;
            case "state":
                Log($"me #{_me.Id} {_me.Position} radio {HasRadio} standing {_standing} busy {_checkpoint.Busy} cleared {_checkpoint.Cleared} inpost {_zones.InCheckpoint(_me.Position)} {_raid.Describe()} own faults [{_parts}] end {(End is LocalEnd own ? own.Exits.Describe() : End.ToString())}");
                break;
            case "near":
                var bot = Find(a[1]);
                if (bot == null) { Log("nobody"); break; }
                var from = bot.Player.Position;
                var way = Quaternion.Euler(0f, a.Length > 3 ? float.Parse(a[3]) : 0f, 0f) * bot.Player.LookDirection;
                way.y = 0f;
                var spot = from + way.normalized * float.Parse(a[2]);
                // on the walkable ground nearest to that, not under the hill
                Go(UnityEngine.AI.NavMesh.SamplePosition(spot, out var ground, 25f, -1) ? ground.position : spot);
                Face(bot);
                _watched = bot;
                break;
            case "radio":
                End.Report(Enum.Parse<UnLine>(a[1]));
                break;
            case "order":
                Order(Find(a[1])?.Player, Enum.Parse<UnLine>(a[2]));
                break;
            case "loud":
                Plugin.RadioLoudness.Value = float.Parse(a[1]);
                break;
            case "volume":
                MonoBehaviourSingleton<BetterAudio>.Instance.Master.SetFloat("MasterVolume", float.Parse(a[1]));
                break;
            case "oldradio":
                RadioMeter.Old = a[1] == "on";
                break;
            case "face":
                Face(Find(a[1]));
                break;
            case "away":
                _me.Rotation = new Vector2(_me.Rotation.x + 180f, 0f);
                break;
            case "watch":
                _watched = a.Length > 1 ? Find(a[1]) : null;
                break;
            case "zone":
                var z = _zones.Sealed.Concat(_zones.Reaction).Concat(_zones.Checkpoints).Concat(_zones.Mortar).First(x => x.Id.Contains(a[1]));
                Go(new Vector3(z.Center[0], z.Center[1], z.Center[2]) + (a.Length > 2 ? new Vector3(z.Right[0], 0f, z.Right[2]) * (z.Half[0] + float.Parse(a[2])) : Vector3.zero));
                break;
            case "exits":
                foreach (var e in ((LocalEnd)End).Exits.All)
                    Log($"exit {e.Settings.Name} {e.Status} at {e.transform.position} post {_zones.Checkpoints.Find(c => c.Contains(e.transform.position, 5f, 5f))?.Id ?? "-"} needs clearance {NeedsClearance(e)} open to me {e.InfiltrationMatch(_me)} held {(bool)_heldAt} for {_heldFor:0}s");
                break;
            case "killby":
                // killby <victim> <killer>
                Tracked dead = Find(a[1]), killer = Find(a[2]);
                Log($"{Describe(killer)} kills {Describe(dead)}");
                dead.Player.LastAggressor = killer.Player.Cast<IPlayer>();
                dead.Player.KillMe(EBodyPartColliderType.HeadCommon, 10000f);
                dead.Player.LastAggressor = killer.Player.Cast<IPlayer>();
                break;
            case "bring":
                // bring #12 x y z
                Find(a[1]).Owner.Mover.Teleport(new Vector3(float.Parse(a[2]), float.Parse(a[3]), float.Parse(a[4])));
                break;
            case "gesture":
                Gestures.Show(Find(a[1]).Owner, Enum.Parse<EInteraction>(a[2] + "Gesture"));
                break;
            case "brain":
                BrainPatch.Chaser = a[1] == "bd";
                break;
            case "gear":
                foreach (var p in _raid.Bots.Values.Where(b => UnRoles.Contains(b.Role)).OrderBy(Distance))
                {
                    var worn = p.Player.Profile.Inventory.Equipment;
                    string Of(EFT.InventoryLogic.EquipmentSlot s) => worn.GetSlot(s).ContainedItem?.Template?._name?.Replace("item_equipment_", "") ?? "-";
                    Log($"{NameOf(p.Role)} #{p.Player.Id} {Distance(p):0}m head {Of(EFT.InventoryLogic.EquipmentSlot.Headwear)} armor {Of(EFT.InventoryLogic.EquipmentSlot.ArmorVest)} rig {Of(EFT.InventoryLogic.EquipmentSlot.TacticalVest)}");
                }
                break;
            case "outlaws":
                foreach (var p in _raid.Bots.Values.Where(b => b.Role is WildSpawnType.pmcUSEC or WildSpawnType.pmcBEAR or WildSpawnType.marksman or WildSpawnType.assault))
                    Log($"{p.Role} #{p.Player.Id} {Distance(p):0}m after me {_hostile.Contains(p.Player.Pointer)}, enemy of {_raid.Bots.Values.Count(b => UnRoles.Contains(b.Role) && b.Group?.IsEnemy(p.Player.Cast<IPlayer>()) == true)} of {_raid.Bots.Values.Count(b => UnRoles.Contains(b.Role))} soldiers");
                break;
            case "airshot":
                _signal = (Find(a[1]).Owner, Time.time + 3.5f, true);
                _airShot = (_signal.Soldier, _signal.Until, false);
                break;
            case "shell":
                // shell <seconds>: as if the player had just set off the mortar area
                _raid.ShellAt(_me, MapZones.Load(_raid.World.LocationId).Mortar[0], Time.time + float.Parse(a[1]));
                break;
            case "noradio":
                Radio.Missing = a[1] == "on";
                break;
            case "static":
                Plugin.RadioStatic.Value = float.Parse(a[1]);
                break;
            case "quiet":
                // as if the last fight was 200 seconds ago
                _raid.Duties.Quiet();
                break;
            case "team":
                _raid.CallTeam(_raid.NextCall, a.Length > 1 ? Find(a[1])?.Player : _me, _me.Position);
                break;
            case "help":
                _raid.Duties.CallHelp(_me.Position, null, null, Time.time);
                break;
            case "hostile":
                End.ReportHostile();
                break;
            case "roll":
                // the container rule n times over, without the consequences
                int bad = 0, n2 = int.Parse(a[1]);
                var box2 = Boxes()[0];
                var ids = Perk.Of(_me.Profile);
                float luck = ids.Contains(Perk.Lucky) ? 0.5f : ids.Contains(Perk.Unlucky) ? 2f : 1f;
                for (int k = 0; k < n2; k++)
                {
                    _opened.Clear();
                    _standing = Standing.Neutral;
                    OnLoot(box2.Id, luck);
                    if (_standing == Standing.Enemy) bad++;
                }
                _standing = Standing.Neutral;
                Forgive();
                Log($"rolled {bad} of {n2}");
                break;
            case "stay":
                // for pictures: no exit takes me out
                LocalEnd.Stay = a[1] == "on";
                break;
            case "unclear":
                _checkpoint.Forget();
                break;
            case "allexits":
                foreach (var e in _raid.World.ExfiltrationController.ExfiltrationPoints)
                    if (e && e.Settings != null)
                        Log($"exit {e.Settings.Name} {e.Status} open to me {e.InfiltrationMatch(_me)} chance {e.Settings.Chance} time {e.Settings.ExfiltrationTime} at {e.transform.position} asks [{string.Join(" | ", (string[])e.GetTips(_me.ProfileId) ?? [])}]");
                break;
            case "reach":
                // can you walk there from here, and is there floorFound to stand on inside
                foreach (var way3 in MapZones.AllExits().GroupBy(z => z.Id).Select(g => g.First()))
                {
                    var made = _raid.World.ExfiltrationController.ExfiltrationPoints.FirstOrDefault(e => e && e.Settings?.Name == way3.Id);
                    if (!made) continue;
                    var middle = made.transform.position;
                    bool floorFound = NavMesh.SamplePosition(middle, out var floor, 30f, -1);
                    var route = new NavMeshPath();
                    NavMesh.SamplePosition(_me.Position, out var start, 5f, -1);
                    if (floorFound) NavMesh.CalculatePath(start.position, floor.position, -1, route);
                    float length = 0f;
                    var corners = route.corners;
                    for (int c = 1; c < corners.Length; c++) length += Vector3.Distance(corners[c - 1], corners[c]);
                    Log($"season exit {way3.Id} {made.Status} open to me {made.InfiltrationMatch(_me)} at {middle} ground {(floorFound ? floor.position.ToString() : "none")} in the box {floorFound && way3.Contains(floor.position + Vector3.up)} path {route.status} {length:0}m asks [{string.Join(", ", made.Requirements.Select(r => $"{r.Requirement} {r.Id} {r.Count} {r.RequiredSlot} met {r.Met(_me, made)}"))}]");
                }
                break;
            case "clash":
                // UN containers standing inside a container the map already had
                var boxes = Boxes();
                var ours = boxes[0].transform.parent.parent;
                var others = UnityEngine.Object.FindObjectsOfType<LootableContainer>().Where(c => !c.transform.IsChildOf(ours)).ToArray();
                foreach (var mine in boxes)
                    foreach (var other in others)
                    {
                        if (Vector3.Distance(mine.transform.position, other.transform.position) > 3f) continue;
                        Bounds one = Body(mine.transform.parent), two = Body(other.transform.parent && other.transform.parent.GetComponentsInChildren<LootableContainer>(true).Length == 1 ? other.transform.parent : other.transform);
                        var over = Vector3.Min(one.max, two.max) - Vector3.Max(one.min, two.min);
                        if (over.x > 0.03f && over.y > 0.03f && over.z > 0.03f)
                            Log($"clash {mine.transform.parent.name} {mine.Id} {(mine.ItemOwner != null ? "here" : "not here")} at {mine.transform.position} with {other.name} {other.Id} at {other.transform.position} by {over}");
                    }
                Log($"clash checked {boxes.Length} against {others.Length}");
                break;
            case "boxes":
                // every spot, also the ones this raid left empty: does it stand on something, can one get to it
                var all = Boxes();
                foreach (var g in all.GroupBy(b => b.transform.parent.name))
                    Log($"{g.Key}: {g.Count()} spots, {g.Count(b => b.ItemOwner != null)} in this raid, {g.Count(b => b.ItemOwner != null && !b.gameObject.activeInHierarchy)} of those hidden, {g.Count(b => b.ItemOwner == null && b.transform.parent.gameObject.activeSelf)} left over but visible, things inside {string.Join(' ', g.Where(b => b.ItemOwner != null).Select(b => Inside(b)))}");
                for (int n = 0; n < all.Length; n++)
                {
                    var (gap, on) = Stand(all[n].transform.parent);
                    var foot = all[n].transform.parent.position;
                    bool walk = NavMesh.SamplePosition(foot, out var near, 2.5f, -1);
                    if (Math.Abs(gap) > 0.12f || !walk || a.Length > 1)
                        Log($"box {n} {all[n].transform.parent.name} {all[n].Id} at {foot} {(all[n].ItemOwner != null ? "here" : "not here")} gap {gap:0.00} on {on} walkable {(walk ? Vector3.Distance(foot, near.position).ToString("0.0") : "no")}");
                }
                break;
            case "gobox":
                {
                    // the n-th one that is there, optionally of a kind
                    var here = Boxes().Where(b => b.ItemOwner != null && (a.Length < 3 || b.transform.parent.name.EndsWith(a[2]))).ToArray();
                    var box = here[int.Parse(a[1]) % here.Length];
                    var at = box.transform.parent.position;
                    var best = Enumerable.Range(0, 16).Select(i => at + Quaternion.Euler(0f, i * 22.5f, 0f) * Vector3.forward * 1.3f)
                        .Where(q => NavMesh.SamplePosition(q, out var h, 0.8f, -1) && !Physics.Linecast(h.position + Vector3.up * 1.4f, at + Vector3.up * 0.6f, 1 << 12 | 1 << 11))
                        .OrderBy(q => Vector3.Distance(q, at + box.transform.parent.forward)).DefaultIfEmpty(at + Vector3.forward).First();
                    Go(best);
                    var look = at + Vector3.up * 0.25f - (_me.Position + Vector3.up * 1.5f);
                    _me.Rotation = new Vector2(Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg, -Mathf.Atan2(look.y, new Vector2(look.x, look.z).magnitude) * Mathf.Rad2Deg);
                    Log($"{box.transform.parent.name} {box.Id} at {at} with {Inside(box)} things, name {box.ItemOwner.RootItem.ShortName}, state {box.DoorState}, material {string.Join(',', box.transform.parent.GetComponentsInChildren<MeshRenderer>().Select(r => r.sharedMaterial?.name + "/" + r.sharedMaterial?.shader?.name + "/" + r.isVisible).Distinct())}");
                    break;
                }
            case "search":
                {
                    // what the F key does at the nearest UN container
                    var box = Boxes().Where(b => b.ItemOwner != null).OrderBy(b => Vector3.Distance(b.transform.position, _me.Position)).First();
                    foreach (var offer in InteractionContextHelper.GetAvailableActions(_me.GetComponent<GamePlayerOwner>(), box.Cast<IInteractive>()).Actions)
                        if (offer.Name == "Search") { Log($"{box.Id} {Vector3.Distance(box.transform.position, _me.Position):0.0} m, nearest soldier {_raid.Bots.Values.Where(b => UnRoles.Contains(b.Role) && b.Player).Select(b => Vector3.Distance(b.Player.Position, box.transform.position)).DefaultIfEmpty(-1f).Min():0} m"); offer.Action.Invoke(); }
                    break;
                }
            case "closeloot":
                _me.GetComponent<GamePlayerOwner>().ClearInteractionState();
                EFT.UI.CommonUI.Instance.InventoryScreen.Close();
                break;
            case "leave":
                // what fika's leave key does for a host with nobody else in the raid
                Singleton<AbstractGame>.Instance.Cast<BaseLocalGame<EftGamePlayerOwner>>().Stop(_me.ProfileId, ExitStatus.Survived, null, 0f);
                break;
            case "gone":
                _raid.Remove(_me);
                break;
            case "giveradio":
                Radio.Given.Add(_me.Id);
                break;
            case "who":
                Log($"I am {_me.GetIl2CppType().FullName} / {_me.GetType().FullName}, bots here {Comfort.Common.Singleton<IBotGame>.Instantiated}");
                break;
            case "openbox":
                {
                    var box = Boxes().Where(b => b.ItemOwner != null).OrderBy(b => Vector3.Distance(b.transform.position, _me.Position)).First();
                    box.Interact(new InteractionResult(Enum.Parse<EInteractionType>(a.Length > 1 ? a[1] : "Open")));
                    Log($"{box.Id} {box.DoorState}");
                    break;
                }
            case "walk":
                // season exits off the bots' walkable ground: feel the way from the exit back to ground that leads here
                foreach (var goal in MapZones.AllExits().GroupBy(z => z.Id).Select(g => g.First()))
                    if ((a.Length < 2 || goal.Id.Contains(a[1])) && _raid.World.ExfiltrationController.ExfiltrationPoints.Any(e => e && e.Settings?.Name == goal.Id)) Log(Walk(goal, a.Length > 4 ? new Vector3(float.Parse(a[2]), float.Parse(a[3]), float.Parse(a[4])) : (Vector3?)null));
                break;
            case "goexit":
                var way2 = _raid.World.ExfiltrationController.ExfiltrationPoints.First(e => e && e.Settings?.Name == a[1]);
                Go(way2.transform.position);
                break;
            case "exit":
                var gate = ((LocalEnd)End).Exits.All.First(e => e.Settings.Name.Contains(string.Join(' ', a.Skip(1)), StringComparison.OrdinalIgnoreCase));
                Go(gate.transform.position);
                break;
            case "entry":
                // as if I had spawned on the side this exit is for
                var side = ((LocalEnd)End).Exits.All.First(e => e.Settings.Name.Contains(string.Join(' ', a.Skip(1)), StringComparison.OrdinalIgnoreCase));
                _me.Profile.Info.EntryPoint = side.EligibleEntryPoints[0];
                Log($"entry point is now {_me.Profile.Info.EntryPoint}, open to me {side.InfiltrationMatch(_me)}");
                break;
            case "pockets":
                foreach (var b in _raid.Bots.Values.Where(b => UnRoles.Contains(b.Role)))
                {
                    var worn = b.Player.Equipment.GetSlot(EFT.InventoryLogic.EquipmentSlot.Pockets).ContainedItem?.TryCast<EFT.InventoryLogic.CompoundItem>();
                    Log($"{NameOf(b.Role)} #{b.Player.Id} pockets {worn?.StringTemplateId} grids {worn?.Grids?.Length}");
                }
                break;
            case "freeze":
                foreach (var b in _raid.Bots.Values.Where(b => b.Owner && NameOf(b.Role).Contains(a[1], StringComparison.OrdinalIgnoreCase)))
                {
                    b.Owner.StopMove();
                    b.Owner.Mover.MovementPause(float.Parse(a[2]), false);
                }
                break;
            case "fire":
                // really shoots: fire <bot> <seconds>
                _target = Find(a[1]);
                _fireUntil = Time.time + float.Parse(a[2]);
                // fire <bot> <seconds> head: he survives it, to see shots bounce off a helmet
                _atHead = a.Length > 3;
                if (_atHead) _target.Player.ActiveHealthController.SetDamageCoeff(0f);
                Face(_target.Player.PlayerBones.Spine3.position);
                _me.HandsController.TryCast<Player.FirearmController>().SetTriggerPressed(true);
                break;
            case "drink":
                foreach (var item in _me.Profile.Inventory.GetPlayerItems(EFT.InventoryLogic.EPlayerItems.Equipment).ToArray().Where(i => i.StringTemplateId.StartsWith(a[1])).Take(1))
                {
                    Log($"drinking {item.ShortName.Localized()} {typeof(EFT.HealthSystem.IHealthController).GetMethods().First(m => m.Name == "ApplyItem" && m.GetParameters()[1].ParameterType == typeof(EBodyPart)).Invoke(_me.HealthController, [item, EBodyPart.Common, null])}");
                }
                break;
            case "open":
                var part2 = Door(a[1]);
                Log($"{part2.name} {part2.DoorState} operable {part2.Operatable} at {part2.transform.position}");
                if (a.Length < 3) part2.Interact(new InteractionResult(part2.DoorState == EDoorState.Open ? EInteractionType.Close : EInteractionType.Open));
                break;
            case "unlock":
                // through the action the player gets at the door
                var shut = Door(a[1]);
                Log($"{shut.name} {shut.DoorState} key {shut.KeyId}");
                foreach (var offer in InteractionContextHelper.GetAvailableActions(_me.GetComponent<GamePlayerOwner>(), shut.Cast<IInteractive>()).Actions)
                    if (offer.Name == "Unlock") offer.Action.Invoke();
                break;
            case "locked":
                foreach (var d in LocationScene.GetAllObjects<WorldInteractiveObject>(false).ToArray())
                    if (d && d.DoorState == EDoorState.Locked && _me.Profile.Inventory.GetPlayerItems(EFT.InventoryLogic.EPlayerItems.Equipment).ToArray().Any(i => i.StringTemplateId == d.KeyId))
                        Log($"locked {d.Id} {d.name} key {d.KeyId} at {d.transform.position}");
                break;
            case "look":
                Face(new Vector3(float.Parse(a[1]), float.Parse(a[2]), float.Parse(a[3])));
                break;
            case "cars":
                // what opens on the season's vehicles, and which decals lie on or near those parts
                var decals = UnityEngine.Object.FindObjectsOfType<StaticDeferredDecal>();
                foreach (var part in UnityEngine.Object.FindObjectsOfType<WorldInteractiveObject>())
                {
                    string path = PathTo(part.transform);
                    if (!path.Contains("Untar", StringComparison.OrdinalIgnoreCase) && !path.Contains("_UN", StringComparison.OrdinalIgnoreCase)) continue;
                    if (a.Length > 1 && !path.Contains(a[1], StringComparison.OrdinalIgnoreCase)) continue;
                    var near = decals.Where(d => Vector3.Distance(d.transform.position, part.transform.position) < 1.6f).ToArray();
                    Log($"part {path} {part.GetIl2CppType().Name} {part.Id} {part.DoorState} operable {part.Operatable} at {part.transform.position} angles {part.OpenAngle}/{part.CloseAngle}; decals {near.Length}, moving with it {near.Count(d => d.transform.IsChildOf(part.transform))}: {string.Join(", ", near.Take(6).Select(d => PathTo(d.transform) + " " + d._material?.name))}");
                }
                break;
            case "perks":
                PerkTest(a);
                break;
            case "transit":
                foreach (var hop in UnityEngine.Resources.FindObjectsOfTypeAll<EFT.Interactive.TransitPoint>())
                {
                    if (!hop || !hop.gameObject.scene.IsValid()) continue;
                    Log($"transit {hop.parameters?.id} {hop.parameters?.location} active {hop.parameters?.active} at {hop.transform.position}");
                    if (a.Length > 1 && hop.parameters?.location == a[1]) Go(hop.transform.position);
                }
                break;
            case "second":
                // from here on UNTAR treats this bot like another person, what he'd hear goes to the log
                _raid.Add(Find(a[1]).Player, new LogEnd(a[1]));
                break;
            case "as":
                // as 1 state: any of these commands from the second player's side
                _raid.Players[int.Parse(a[1])].Run(a[2..]);
                break;
            case "step":
                // the second player steps into this UN exit
                ((LogEnd)End).At = a.Length > 1 ? _raid.World.ExfiltrationController.ExfiltrationPoints.First(e => e && e.Settings?.Name.Contains(string.Join(' ', a.Skip(1)), StringComparison.OrdinalIgnoreCase) == true) : null;
                Log(((LogEnd)End).At ? $"must wait {MustWait(((LogEnd)End).At)}" : "stepped out");
                break;
            case "loot":
                // loot <luck>: opens some UN container
                OnLoot("test" + Time.time, float.Parse(a[1]));
                break;
            case "seals":
                Log("sealed for me: " + string.Join(", ", _sealed.Select(q => q.Id)));
                break;
            case "taken":
                foreach (var g in _raid.Bots.Values.Where(b => b.Owner && _raid.IsTaken(b.Owner, this))) Log($"taken by another {Describe(g)}");
                break;
            case "folder":
                // folder: where the raid's quest items lie and what I'm looking at. folder take: press Take on what I'm looking at
                foreach (var loot in _raid.World.QuestItemsList)
                    Log($"quest item {loot.Item.StringTemplateId} at {loot.transform.position:F2} turned {loot.transform.eulerAngles:F0} {loot.gameObject.activeInHierarchy}");
                foreach (var stash in UnityEngine.Object.FindObjectsOfType<EFT.Interactive.TriggerWithId>())
                    if (stash.Id != null && stash.Id.StartsWith("untar_control")) Log($"stash {stash.Id} at {stash.transform.position:F2}");
                Log($"looking at {_me.InteractableObject?.ToString() ?? "nothing"}, holding quest items: {string.Join(", ", _me.Profile.Inventory.GetPlayerItems(EFT.InventoryLogic.EPlayerItems.QuestItems).ToArray().Select(i => i.StringTemplateId))}");
                foreach (var i in _me.Profile.Inventory.GetPlayerItems(EFT.InventoryLogic.EPlayerItems.QuestItems).ToArray()) Log($"carried {i.StringTemplateId} {i.Id} found in raid {i.SpawnedInSession}");
                foreach (var step in _me._questController.Quests.GetConditional(new EFT.MongoID("b496634a1136bcd18ac9121b")).ProgressCheckers) Log($"rerouting {step.Key.id} {step.Key.GetIl2CppType().Name} {step.Value.CurrentValue} of {step.Key.value} done {step.Value.IsCompleted()}");
                if (_me.InteractableObject != null)
                    foreach (var offer in InteractionContextHelper.GetAvailableActions(_me.GetComponent<GamePlayerOwner>(), _me.InteractableObject).Actions)
                    {
                        Log($"offer {offer.Name} {offer.TargetName} {offer.Disabled}");
                        if (a.Length > 1 && offer.Name.Equals(a[1], StringComparison.OrdinalIgnoreCase)) offer.Action.Invoke();
                    }
                break;
            case "act":
                // act [name]: what the screen offers me, and press one of them
                Log($"in zone {(_me.PlaceItemZone ? _me.PlaceItemZone.Id : "none")}, marker fits {_me.AllowToPlantBeacon}, at {_me.Position:F2}");
                if (_me.GetComponent<GamePlayerOwner>().AvailableInteractionState.Value is { } shown)
                    foreach (var offer in shown.Actions.ToArray())
                    {
                        Log($"offer {offer.Name} {offer.TargetName} {offer.Disabled}");
                        if (a.Length > 1 && offer.Name.Contains(a[1], StringComparison.OrdinalIgnoreCase)) offer.Action.Invoke();
                    }
                break;
            case "steps":
                // steps <quest id>: how far each step of it is
                foreach (var step in _me._questController.Quests.GetConditional(new EFT.MongoID(a[1])).ProgressCheckers) Log($"step {step.Key.id} {step.Key.GetIl2CppType().Name} {step.Value.CurrentValue} of {step.Key.value} done {step.Value.IsCompleted()}");
                break;
            case "secret":
                // secret [go|map]: exits you have to find first
                foreach (var hidden in _raid.World.ExfiltrationController.SecretExfiltrationPoints)
                {
                    Log($"secret exit {hidden.Settings.Name} {hidden.Status} open to me {hidden.InfiltrationMatch(_me)} item {hidden.Settings.Id} given {hidden.ItemTransferred} time {hidden.Settings.ExfiltrationTime} at {hidden.transform.position:F2}");
                    if (a.Length > 1 && a[1] == "go") Go(hidden.transform.position);
                    if (a.Length < 2 || a[1] != "map") continue;
                    // its map can't be carried in, so put one in my bag and do what picking it up does
                    var map = Singleton<ItemFactory>.Instance.CreateItem(EFT.MongoID.Generate().ToString(), hidden.Settings.Id.ToString(), null);
                    var bag = _me.Inventory.Equipment.GetSlot(EFT.InventoryLogic.EquipmentSlot.Backpack).ContainedItem.Cast<EFT.InventoryLogic.CompoundItem>();
                    Log($"map in the bag {bag.Grids[0].AddAnywhere(map, EFT.InventoryLogic.EErrorHandlingType.Ignore).Succeeded}");
                    hidden.ExternalDiscoverOfPoint(false);
                }
                break;
            case "tp":
                Go(new Vector3(float.Parse(a[1]), float.Parse(a[2]), float.Parse(a[3])));
                break;
        }
    }

    private static string PathTo(Transform at)
    {
        string path = at.name;
        for (int i = 0; i < 5 && at.parent; i++) path = (at = at.parent).name + "/" + path;
        return path;
    }

    // "Memory.GoalTarget" walks properties, a trailing ? lists what is there, X() calls without arguments
    private static string Read(object at, string path)
    {
        try
        {
            foreach (string part in path.Split('.'))
            {
                if (at == null) return "null";
                var type = at.GetType();
                if (part == "?")
                    return string.Join("; ", type.GetProperties().Where(p => p.GetIndexParameters().Length == 0 && (p.PropertyType.IsPrimitive || p.PropertyType.IsEnum || p.PropertyType == typeof(string) || p.PropertyType == typeof(Vector3)) && !p.Name.StartsWith("_") && !p.Name.StartsWith("Native"))
                        .Select(p => { try { return p.Name + "=" + p.GetValue(at); } catch { return p.Name + "=!"; } }));
                if (part.EndsWith("()")) at = type.GetMethod(part[..^2], Type.EmptyTypes)?.Invoke(at, null);
                else if (type.GetProperty(part) is { } property) at = property.GetValue(at);
                else return $"no {part} in {type.Name}";
            }
            return at?.ToString() ?? "null";
        }
        catch (Exception e) { return (e.InnerException ?? e).Message.Split('\n')[0]; }
    }

    // from the exit towards the nearest ground that bots can walk to from my spawn, half a metre at a time
    private string Walk(Zone goal, Vector3? start)
    {
        int solid = 0, player = LayerMask.NameToLayer("Player");
        for (int layer = 0; layer < 32; layer++)
            if (layer != player && !Physics.GetIgnoreLayerCollision(player, layer)) solid |= 1 << layer;
        const float step = 0.5f;
        var middle = new Vector3(goal.Center[0], goal.Center[1], goal.Center[2]);
        var borders = UnityEngine.Object.FindObjectsOfType<BorderZone>();
        // routes give up over long ways, so: walkable to where any bot is
        var bots = _raid.Bots.Values.Where(b => b.Player).Select(b => b.Player.Position).ToArray();

        bool Joined(Vector3 at)
        {
            foreach (var bot in bots.OrderBy(b => (b - at).sqrMagnitude).Take(6))
            {
                var route = new NavMeshPath();
                if (NavMesh.SamplePosition(bot, out var there, 2f, -1) && NavMesh.CalculatePath(there.position, at, -1, route) && route.status == NavMeshPathStatus.PathComplete) return true;
            }
            return false;
        }

        bool Ground(Vector3 from, float down, out Vector3 at)
        {
            at = default;
            if (!Physics.Raycast(from, Vector3.down, out var hit, down, solid, QueryTriggerInteraction.Ignore)) return false;
            at = hit.point;
            return !Physics.CheckCapsule(at + Vector3.up * 0.65f, at + Vector3.up * 1.2f, 0.25f, solid, QueryTriggerInteraction.Ignore);
        }

        var target = start ?? middle;
        float best = float.MaxValue;
        for (int x = -30; x <= 30 && start == null; x++)
            for (int z = -30; z <= 30; z++)
                for (int y = -2; y <= 2; y++)
                {
                    var probe = middle + new Vector3(x * 5f, y * 6f, z * 5f);
                    float far = (probe - middle).sqrMagnitude;
                    if (far < best && NavMesh.SamplePosition(probe, out var near, 3f, -1) && Joined(near.position)) (best, target) = (far, near.position);
                }

        var open = new System.Collections.Generic.PriorityQueue<(int X, int Z, Vector3 At), float>();
        var from0 = new System.Collections.Generic.Dictionary<(int, int, int), ((int, int, int) Key, Vector3 At, float Run)>();
        for (int x = -60; x <= 60; x++)
            for (int z = -60; z <= 60; z++)
                for (float y = goal.Half[1]; y > -goal.Half[1]; y -= 2f)
                {
                    var from = middle + new Vector3(x * step, y, z * step);
                    if (!goal.Contains(from) || !Ground(from, 2f, out var at) || !goal.Contains(at + Vector3.up)) continue;
                    var key = (x, z, Mathf.RoundToInt(at.y));
                    if (from0.TryAdd(key, (key, at, 0f))) open.Enqueue((x, z, at), Vector3.Distance(at, target));
                }
        int inside = open.Count;
        float closest = float.MaxValue;
        var stuck = middle;
        while (open.Count > 0 && from0.Count < 150000)
        {
            var (x, z, at) = open.Dequeue();
            var key = (x, z, Mathf.RoundToInt(at.y));
            float run = from0[key].Run, left = Vector3.Distance(at, target);
            if (left < closest) (closest, stuck) = (left, at);
            if (start != null ? left < 1.5f : left < 12f && NavMesh.SamplePosition(at, out var near, 0.6f, -1) && Joined(near.position))
            {
                var danger = new System.Collections.Generic.SortedSet<string>();
                var way = new System.Collections.Generic.List<Vector3>();
                float up = 0f, drop = 0f;
                for (var k = key; ; k = from0[k].Key)
                {
                    var here = from0[k].At;
                    if (way.Count > 0) (up, drop) = (Mathf.Max(up, way[^1].y - here.y), Mathf.Max(drop, here.y - way[^1].y));
                    way.Add(here);
                    foreach (var border in borders)
                        if (border && border.isActiveAndEnabled && border.Collider && border.Collider.enabled && border.Collider.bounds.Contains(here + Vector3.up)) danger.Add($"{border.GetIl2CppType().Name}:{border.name}");
                    if (from0[k].Key.Equals(k)) break;
                }
                var marks = Enumerable.Range(0, 7).Select(i => way[i * (way.Count - 1) / 6]);
                return $"{goal.Id}: {inside} standing spots inside, on foot from walkable {at}, {run:0}m to the exit, steepest step {drop:0.0} up / {up:0.0} down, border zones on the way [{string.Join(",", danger)}] via {string.Join(" ", marks)}";
            }
            for (int side = 0; side < 4; side++)
            {
                int nx = x + (side == 0 ? 1 : side == 1 ? -1 : 0), nz = z + (side == 2 ? 1 : side == 3 ? -1 : 0);
                // up to a jump from here to there or back
                var from = new Vector3(middle.x + nx * step, at.y + 1.1f, middle.z + nz * step);
                if (!Ground(from, 2.2f, out var next)) continue;
                var to = (nx, nz, Mathf.RoundToInt(next.y));
                if (from0.TryAdd(to, (key, next, run + Vector3.Distance(at, next)))) open.Enqueue((nx, nz, next), run + Vector3.Distance(at, next) + Vector3.Distance(next, target) * 1.5f);
            }
        }
        return $"{goal.Id}: {inside} standing spots inside, NOT connected to {target}, tried {from0.Count} spots, got to {stuck}, {closest:0.0}m short";
    }

    private static Bounds Body(Transform of)
    {
        var parts = of.GetComponentsInChildren<MeshRenderer>(true);
        var all = parts.Length > 0 ? parts[0].bounds : new Bounds(of.position, Vector3.zero);
        foreach (var part in parts) all.Encapsulate(part.bounds);
        return all;
    }

    private static LootableContainer[] Boxes()
    {
        var home = GameObject.Find("UN containers");
        return home ? home.GetComponentsInChildren<LootableContainer>(true) : [];
    }

    private static int Inside(LootableContainer box) => box.ItemOwner.RootItem.TryCast<EFT.InventoryLogic.CompoundItem>()?.Grids?.Sum(g => g.ItemCollection.Count) ?? -1;

    // how far the lowest point of it is above whatever is under it
    private static (float, string) Stand(Transform body)
    {
        var model = body.GetComponentsInChildren<MeshFilter>(true).First(m => m.name.EndsWith("LOD0") && !m.name.Contains("SHADOW") && m.transform.parent == body);
        var b = model.sharedMesh.bounds;
        var corners = Enumerable.Range(0, 8).Select(i => model.transform.TransformPoint(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1)))).ToArray();
        float low = corners.Min(c => c.y);
        var middle = model.transform.TransformPoint(b.center);
        float highest = float.MinValue;
        string on = "nothing";
        foreach (float reach in new[] { 0f, 0.6f })
            foreach (var c in corners)
            {
                var from = Vector3.Lerp(middle, c, reach);
                from.y = low + 0.3f;
                foreach (var hit in Physics.RaycastAll(from, Vector3.down, 5f, 1 << 11 | 1 << 12 | 1 << 18))
                    if (!hit.collider.isTrigger && !hit.transform.IsChildOf(body) && hit.point.y > highest) (highest, on) = (hit.point.y, hit.collider.name);
            }
        return (low - highest, on);
    }

    private void Go(Vector3 to)
    {
        foreach (float reach in new[] { 1f, 2f, 3f })
            if (NavMesh.SamplePosition(to, out var hit, reach, -1)) { to = hit.position; break; }
        _me.Teleport(to + Vector3.up * 0.1f, true);
        Log($"moved to {to}");
    }

    private void Face(Tracked bot)
    {
        if (bot == null) return;
        var d = bot.Player.Position - _me.Position;
        _me.Rotation = new Vector2(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, -Mathf.Atan2(d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg);
    }

    private float Distance(Tracked b) => Vector3.Distance(b.Player.Position, _me.Position);

    private Tracked Find(string role) => role.StartsWith('#') ? _raid.Bots.Values.FirstOrDefault(b => "#" + b.Player.Id == role) : _raid.Bots.Values.Where(b => b.Role.ToString().Contains(role, StringComparison.OrdinalIgnoreCase) || NameOf(b.Role).Contains(role, StringComparison.OrdinalIgnoreCase)).OrderBy(Distance).FirstOrDefault();

    private string Describe(Tracked b)
    {
        var o = b.Owner;
        return $"{NameOf(b.Role)} #{b.Player.Id} squad {(long)b.Squad & 0xffff:x} {Distance(b):0}m at {b.Player.Position} enemy-of-me {b.Group?.IsEnemy(_me.Cast<IPlayer>())} has-enemy {o?.Memory?.HaveEnemy} goal {o?.Memory?.GoalEnemy?.Person?.Profile?.Info?.Settings?.Role} brain {o?.Brain?.BaseBrain?.ShortName()} layer {o?.Brain?.ActiveLayerName()} patrol {o?.PatrollingData?.Status}";
    }

    private static string NameOf(WildSpawnType role) => role switch { UnRoles.Patrolman => "patrolman", UnRoles.Security => "security", UnRoles.Qrf => "qrf", UnRoles.Sniper => "sniper", _ => role.ToString() };

    private static void Log(string text) => Plugin.Logger.LogInfo("[test] " + text);
}

// stands in for the end an add-on would put on another pc
internal sealed class LogEnd(string name) : PlayerEnd
{
    internal ExfiltrationPoint At;
    private bool _shut;

    internal override void Show(string text, bool bad = false) => Log($"reads {(bad ? "(bad) " : "")}{text}");
    internal override void Relay(Player soldier, UnLine line, int recording) => Log($"hears #{soldier.Id} {line} {recording} {Voice.Recording(soldier, line, recording)?.name}");
    internal override void Report(UnLine line) => Log($"hears headquarters {line}");
    internal override void ReportHostile() => Log("hears headquarters call him hostile");
    internal override void ShutExits(bool shut) => Log($"exits {((_shut = shut) ? "shut" : "open")}");
    internal override ExfiltrationPoint WaitsAt => _shut ? null : At;
    internal override void Proceed(ExfiltrationPoint exit) => Log($"may leave by {exit.Settings.Name}");
    public override string ToString() => $"{name} shut {_shut} at {(At ? At.Settings.Name : "-")}";
    private void Log(string text) => Plugin.Logger.LogInfo($"[test] player {name} {text}");
}

// what really reaches the ears while the radio talks: the whole mix, and just before it
internal static class RadioMeter
{
    internal static bool Old;
    private static readonly Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<float> Block = new(1024);
    private static double _sum, _before;
    private static float _peak;
    private static int _count, _quiet;
    private static string _name;

    internal static void Tick(AudioSource source)
    {
        AudioListener.GetOutputData(Block, 0);
        double sum = 0;
        float peak = 0f;
        for (int i = 0; i < Block.Length; i++) { sum += Block[i] * Block[i]; peak = Mathf.Max(peak, Mathf.Abs(Block[i])); }
        sum /= Block.Length;
        if (source && source.isPlaying)
        {
            _name = source.clip.name;
            _sum += sum;
            _count++;
            _peak = Mathf.Max(_peak, peak);
            return;
        }
        if (_count > 0)
        {
            Plugin.Logger.LogInfo($"[meter] {_name} old {Old}: {10 * Math.Log10(_sum / _count + 1e-12):0.0} dB, peak {20 * Math.Log10(_peak + 1e-9):0.0}, without radio {10 * Math.Log10(_before / Math.Max(_quiet, 1) + 1e-12):0.0} dB, {_count} frames");
            (_sum, _count, _peak, _before, _quiet) = (0, 0, 0f, 0, 0);
        }
        _before += sum;
        _quiet++;
    }
}
#endif
