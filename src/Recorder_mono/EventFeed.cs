using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Logging;
using HarmonyLib;
using Mirage;
using NuclearOption.Chat;
using NuclearOption.Networking;
using UnityEngine;

namespace NOBlackBox
{
    // Tomo's Nukes 2026-11-04: public chat, kill lines, base captures and ejections as events for a replay viewer.
    // Lines for the viewer, each "[kind key=value ...] readable tail". Values are percent-encoded (% space ] = | , \ and
    // control characters); the tail is for Tacview only (commas escaped, no |, no newlines).
    //   0,Event=Message|<sender's aircraft id, if flying and recorded>|[chat side= rank= name= text=] [rank] Name: text
    //     Public chat only: no team chat, no server or bot lines, no "!" or "/" commands, no bare-number votes. A Steam ID
    //     never reaches the file: mentions become the player's name or go, rich text and links are stripped.
    //   0,Event=Destroyed|<victim id>|[kill how= kind= vname= vside= vplayer= killer= kside= kid= kplayer= ff= weapon=] ...
    //     One per kill the game reports (Unit.ReportKilled), crashes included. The killer is the top damager with at least
    //     1 damage (NukeStats' rule, so it names who players saw); kid only while the recorder still has that object.
    //   0,Event=Message|<aircraft id>|[eject name= side= player=] Name ejected
    //   0,Event=Message|[capture base= side= from=] Side captured Base
    //     Real captures only (the game's Capture.ForceCapture: troops in the zone, or a mission's takeover); not the
    //     mission setting its bases at the start. The game makes a base neutral before the capturer takes it, so "from" is
    //     the side that held it before it went neutral (empty for a base that started neutral).
    // Hooks run inside the game's own code: a recorder problem never breaks it. None of them is generic.
    internal static class EventFeed
    {
        private static ManualLogSource? log;
        private static bool warned;
        internal static bool applied;

        internal static void Apply(Harmony harmony, ManualLogSource logger)
        {
            log = logger;
            int ok = 0;
            ok += Patch(harmony, FindUserCode(typeof(ChatManager), "UserCode_CmdSendChatMessage"), nameof(ChatPost), true) ? 1 : 0;
            // 2026-12-17 (game 0.35): ReportKilled() only calls ReportKilled(KillCause), and drowned units are reported straight
            // through the second one (WaterBlock, GroundVehicle), so that is the one every kill passes
            ok += Patch(harmony, AccessTools.Method(typeof(Unit), nameof(Unit.ReportKilled), new[] { typeof(KillCause) }), nameof(KilledPost), true) ? 1 : 0;
            ok += Patch(harmony, AccessTools.Method(typeof(Aircraft), nameof(Aircraft.SpawnEjectingPilot)), nameof(EjectPost), true) ? 1 : 0;
            ok += Patch(harmony, AccessTools.Method(typeof(Airbase), "CaptureFaction"), nameof(CapturePre), false) ? 1 : 0;
            ok += Patch(harmony, AccessTools.Method(typeof(Airbase), "CaptureFaction"), nameof(CapturePost), true) ? 1 : 0;
            ok += Patch(harmony, AccessTools.Method(typeof(Capture), nameof(Capture.ForceCapture)), nameof(ForcePre), false) ? 1 : 0;
            ok += Patch(harmony, AccessTools.Method(typeof(Capture), nameof(Capture.ForceCapture)), nameof(ForcePost), true) ? 1 : 0;
            applied = ok > 0;
            logger.LogInfo($"[events] {ok} of 7 event hooks applied");
        }

        // the game's generated name ends in a number that can change with a game update: find it by its prefix
        private static MethodInfo? FindUserCode(Type t, string prefix)
        {
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
            {
                if (m.Name.StartsWith(prefix, StringComparison.Ordinal)) return m;
            }
            return null;
        }

        private static bool Patch(Harmony harmony, MethodInfo? target, string method, bool postfix)
        {
            try
            {
                if (target == null) { log?.LogWarning($"[events] {method}: game method not found, not recorded"); return false; }
                if (target.IsGenericMethod || target.DeclaringType!.IsGenericType) { log?.LogWarning($"[events] {method}: generic, not hooked"); return false; }
                HarmonyMethod hm = new HarmonyMethod(typeof(EventFeed), method);
                if (postfix) harmony.Patch(target, postfix: hm); else harmony.Patch(target, prefix: hm);
                return true;
            }
            catch (Exception e) { log?.LogWarning($"[events] {method} not hooked: {e.Message}"); return false; }
        }

        private static void Fail(Exception e)
        {
            if (warned) return;
            warned = true;
            log?.LogWarning($"[events] an event hook failed once (no more warnings): {e.Message}");
        }

        private static bool Recording => Plugin.isRecording && Recorder_mono.Current != null;

        // ------------------------------------------------------------------ text

        private static readonly Regex richText = new Regex(@"<[^>]*>");
        private static readonly Regex mention = new Regex(@"\[@\s*(\d+)\s*\]");
        private static readonly Regex steamId = new Regex(@"7656119\d{10}");

        // a header value: percent-encode % space ] = | , \ and control characters
        internal static string Enc(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s!.Length + 8);
            foreach (char c in s)
            {
                if (c == '%' || c == ' ' || c == ']' || c == '=' || c == '|' || c == ',' || c == '\\' || c < 0x20 || c == 0x7f)
                {
                    foreach (byte b in Encoding.UTF8.GetBytes(c.ToString())) sb.Append('%').Append(b.ToString("X2"));
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        // the readable tail: commas escaped for Tacview, no | and no line breaks
        internal static string Tail(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s!.Length + 4);
            foreach (char c in s)
            {
                if (c == '|' || c < 0x20 || c == 0x7f) sb.Append(' ');
                else if (c == ',') sb.Append("\\,");
                else if (c == '\\') sb.Append('/');
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private static string Plain(string? s) => richText.Replace(s ?? "", "").Trim();

        // chat text with mentions turned into names (or dropped), rich text and links gone, and no Steam ID left anywhere
        private static string CleanChat(string message)
        {
            string s = mention.Replace(message, m =>
            {
                try
                {
                    if (ulong.TryParse(m.Groups[1].Value, out ulong id))
                    {
                        foreach (Player pl in UnitRegistry.playerLookup.Values)
                        {
                            if (pl != null && pl.SteamID == id)
                            {
                                string n = ACMIAircraft_mono.PilotNameOf(pl);
                                return n == "" ? "" : "@" + n;
                            }
                        }
                    }
                }
                catch { }
                return "";
            });
            s = Plain(s);
            s = steamId.Replace(s, "");
            return s.Trim();
        }

        private static string Side(FactionHQ? hq)
        {
            try { return hq?.faction?.factionName ?? ""; } catch { return ""; }
        }

        private static string IdOf(long unitId)
        {
            ACMIUnit_mono? rec = Recorder_mono.Current?.RecordedUnit(unitId);
            return rec == null ? "" : rec.tacviewId.ToString("X");
        }

        private static void Write(string line)
        {
            try { Recorder_mono.Current?.invokeWriterEvent(line); } catch (Exception e) { Fail(e); }
        }

        // ------------------------------------------------------------------ chat

        private static void ChatPost(string message, bool allChat, INetworkPlayer sender)
        {
            try
            {
                if (!Recording || !Configuration.RecordChat.Value || !allChat || string.IsNullOrWhiteSpace(message) || sender == null) return;
                string raw = message.Trim();
                if (raw.StartsWith("!", StringComparison.Ordinal) || raw.StartsWith("/", StringComparison.Ordinal)) return;
                if (raw.Length <= 2 && char.IsDigit(raw[0]) && char.IsDigit(raw[raw.Length - 1])) return;   // a bare ballot vote
                if (!sender.TryGetPlayer<Player>(out Player player) || player == null) return;
                string text = CleanChat(raw);
                if (text == "") return;
                string name = ACMIAircraft_mono.PilotNameOf(player);
                if (name == "") name = "Player";
                string rank = "";
                try { rank = steamId.Replace(Plain(player.ServerTag), "").Trim(); } catch { }
                string side = Side(player.HQ);
                string id = "";
                try { if (player.Aircraft != null && !player.Aircraft.disabled) id = IdOf(player.Aircraft.persistentID.Id); } catch { }
                string tail = (rank != "" ? "[" + rank + "] " : "") + name + ": " + text;
                Write($"0,Event=Message|{(id != "" ? id + "|" : "")}[chat side={Enc(side)} rank={Enc(rank)} name={Enc(name)} text={Enc(text)}] {Tail(tail)}");
            }
            catch (Exception e) { Fail(e); }
        }

        // ------------------------------------------------------------------ kills

        private static FieldInfo? creditFI;
        internal const float CreditNoiseFloor = 1f;   // NukeStats' rule: the top damager, if it did at least 1 damage

        private static bool TopDamager(Unit dead, out PersistentID top)
        {
            top = default;
            creditFI ??= typeof(Unit).GetField("damageCredit", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (!(creditFI?.GetValue(dead) is Dictionary<PersistentID, float> credit)) return false;
            float best = 0f; bool have = false;
            foreach (KeyValuePair<PersistentID, float> e in credit)
            {
                if (e.Value >= best) { best = e.Value; top = e.Key; have = true; }   // >= : last max wins, as the game
            }
            return have && best >= CreditNoiseFloor;
        }

        private struct Hit { internal float time; internal long owner; internal string weapon; internal Vector3 pos; }
        private static readonly List<Hit> hits = new List<Hit>();

        // from the recorder's detonation hook: who set off which warhead where, for the kill line's weapon
        internal static void NoteHit(Missile missile)
        {
            try
            {
                if (missile == null) return;
                float now = Time.timeSinceLevelLoad;
                hits.RemoveAll(h => now - h.time > 20f || h.time > now);
                if (hits.Count > 400) hits.RemoveRange(0, hits.Count - 400);
                hits.Add(new Hit { time = now, owner = missile.ownerID.Id, weapon = (missile.definition.unitName ?? "").Trim(), pos = missile.transform.position });
            }
            catch (Exception e) { Fail(e); }
        }

        private static string WeaponFor(long killer, Vector3 victimPos)
        {
            float now = Time.timeSinceLevelLoad;
            string best = ""; float bestT = -1f;
            foreach (Hit h in hits)
            {
                if (h.owner != killer || now - h.time > 15f || h.time > now) continue;
                if ((h.pos - victimPos).sqrMagnitude > 2000f * 2000f) continue;
                if (h.time > bestT) { bestT = h.time; best = h.weapon; }
            }
            return best;
        }

        private static readonly HashSet<long> killed = new HashSet<long>();

        private static void KilledPost(Unit __instance)
        {
            try
            {
                if (!Recording || !Configuration.RecordEvents.Value || __instance == null) return;
                long vid = __instance.persistentID.Id;
                if (!killed.Add(vid)) return;   // one line per unit
                string victimId = IdOf(vid);
                if (victimId == "") return;
                string kind = __instance is Missile ? "Munition" : __instance is Building ? "Building" : __instance is Aircraft ? "Aircraft"
                    : __instance is Ship ? "Ship" : "Vehicle";
                bool vplayer = __instance is Aircraft va && va.Player != null;
                string vname = vplayer ? ACMIAircraft_mono.PilotNameOf(((Aircraft)__instance).Player) : "";
                if (vname == "") vname = (__instance.unitName ?? __instance.definition.unitName ?? "").Trim();
                string vside = Side(__instance.NetworkHQ);

                string killer = "", kside = "", kid = "", weapon = ""; bool kplayer = false;
                if (TopDamager(__instance, out PersistentID top) && UnitRegistry.TryGetPersistentUnit(top, out PersistentUnit pu) && pu != null)
                {
                    kplayer = pu.player != null;
                    killer = kplayer ? ACMIAircraft_mono.PilotNameOf(pu.player!) : "";
                    if (killer == "") killer = (pu.unitName ?? pu.definition?.unitName ?? "").Trim();
                    kside = Side(pu.GetHQ());
                    kid = IdOf(top.Id);
                    weapon = WeaponFor(top.Id, __instance.transform.position);
                }
                bool hasKiller = killer != "";
                string how = !hasKiller ? (kind == "Aircraft" ? "crashed" : kind == "Building" ? "collapsed" : "destroyed")
                    : kind switch { "Aircraft" => "shotdown", "Building" => "demolished", "Munition" => "intercepted", "Ship" => "sank", _ => "destroyed" };
                bool ff = hasKiller && kside != "" && kside == vside;
                string verb = how switch { "shotdown" => "shot down", "crashed" => "crashed", "collapsed" => "collapsed", "demolished" => "demolished",
                    "intercepted" => "intercepted", "sank" => "sank", _ => "destroyed" };
                string tail = hasKiller ? $"{killer} {verb} {vname}{(weapon != "" ? " with " + weapon : "")}" : $"{vname} {verb}";
                Write($"0,Event=Destroyed|{victimId}|[kill how={how} kind={kind} vname={Enc(vname)} vside={Enc(vside)} vplayer={(vplayer ? 1 : 0)} "
                    + $"killer={Enc(killer)} kside={Enc(kside)} kid={kid} kplayer={(kplayer ? 1 : 0)} ff={(ff ? 1 : 0)} weapon={Enc(weapon)}] {Tail(tail)}");
            }
            catch (Exception e) { Fail(e); }
        }

        // ------------------------------------------------------------------ ejections

        private static readonly Dictionary<long, float> ejected = new Dictionary<long, float>();

        // no pilotNumber here: it was never used, and the game's own went from int to PilotIndex in 0.35
        private static void EjectPost(Aircraft __instance)
        {
            try
            {
                if (!Recording || !Configuration.RecordEvents.Value || __instance == null) return;
                long id = __instance.persistentID.Id;
                float now = Time.timeSinceLevelLoad;
                if (ejected.TryGetValue(id, out float t) && now - t < 30f && now >= t) return;   // one line per aircraft, not per seat
                ejected[id] = now;
                bool player = __instance.Player != null;
                string name = player ? ACMIAircraft_mono.PilotNameOf(__instance.Player!) : "";
                if (name == "") name = (__instance.definition?.unitName ?? "Aircraft").Trim() + " pilot";
                string aid = IdOf(id);
                Write($"0,Event=Message|{(aid != "" ? aid + "|" : "")}[eject name={Enc(name)} side={Enc(Side(__instance.NetworkHQ))} player={(player ? 1 : 0)}] {Tail(name + " ejected")}");
            }
            catch (Exception e) { Fail(e); }
        }

        // ------------------------------------------------------------------ base captures

        // the side that held each base before the game made it neutral, until someone captures it
        private static readonly Dictionary<Airbase, FactionHQ> heldBefore = new Dictionary<Airbase, FactionHQ>();

        private static void CapturePre(Airbase __instance, out FactionHQ? __state)
        {
            __state = null;
            try { __state = __instance?.CurrentHQ; } catch { }
        }

        // every owner change goes through here (setup, neutral, capture): only note who held a base when it goes neutral
        private static void CapturePost(Airbase __instance, FactionHQ newHQ, FactionHQ? __state)
        {
            try
            {
                if (__instance != null && newHQ == null && __state != null) heldBefore[__instance] = __state;
            }
            catch (Exception e) { Fail(e); }
        }

        private static void ForcePre(ICapturable ___target, out FactionHQ? __state)
        {
            __state = null;
            try { __state = ___target?.CurrentHQ; } catch { }
        }

        private static void ForcePost(ICapturable ___target, FactionHQ hq, FactionHQ? __state)
        {
            try
            {
                if (!(___target is Airbase ab) || ab == null || hq == null || hq == __state) return;
                FactionHQ? before = __state;
                if (before == null && heldBefore.TryGetValue(ab, out FactionHQ held)) before = held;
                heldBefore.Remove(ab);
                if (!Recording || !Configuration.RecordEvents.Value) return;
                string name = "";
                try { name = ab.SavedAirbase?.DisplayName ?? ""; } catch { }
                if (string.IsNullOrEmpty(name)) { try { name = ab.NetworknetworkUniqueName ?? ""; } catch { } }
                if (name == "") name = "Airbase";
                string side = Side(hq), from = Side(before);
                Write($"0,Event=Message|[capture base={Enc(name)} side={Enc(side)} from={Enc(from)}] {Tail(side + " captured " + name)}");
            }
            catch (Exception e) { Fail(e); }
        }

        internal static void Reset()
        {
            killed.Clear();
            ejected.Clear();
            heldBefore.Clear();
            hits.Clear();
        }
    }
}
