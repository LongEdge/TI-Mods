extern alias game;
using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;
using GoalBase = game::PavonisInteractive.TerraInvicta.TIFactionGoalState;
using Invade = game::PavonisInteractive.TerraInvicta.FactionGoal_InvadeEarth;
using Transport = game::PavonisInteractive.TerraInvicta.FactionGoal_TransportCouncilorsWithFleet;

namespace TIInvasionMCIndulgence
{
    // Gives FactionGoal_InvadeEarth (and optionally councilor transports) the same
    // Mission Control indulgence the game already grants to objective FoundHab goals.
    // This bypasses the generic-MC gate in AIDailyFactionPlanner.UpdateShipyardQueues
    // (the "GrantMissionControlIndulgence || AI_AnyAvailabeGenericMissionControl" check)
    // that otherwise permanently blocks alien assault/transport orders when the alien
    // fleet's MC usage exceeds its MC income.
    public static class Main
    {
        const string Owner = "local.ti.invasion.mc.indulgence.100";
        static UnityModManager.ModEntry entry;
        static Harmony harmony;
        static MethodInfo getter;
        static volatile bool enabled = true;
        static volatile bool ready;
        static bool exemptTransport = true;
        static string status = "Starting";
        static string message = "";
        static long invadeHits;
        static long transportHits;
        static long otherCalls;

        static HarmonyMethod PostfixMethod()
        {
            return new HarmonyMethod(typeof(Main).GetMethod("IndulgencePostfix", BindingFlags.Static | BindingFlags.Public));
        }

        public static bool Load(UnityModManager.ModEntry m)
        {
            entry = m;
            m.OnGUI = Draw;
            m.OnToggle = Toggle;
            Config(false);
            try
            {
                PropertyInfo prop = typeof(GoalBase).GetProperty("GrantMissionControlIndulgence", BindingFlags.Public | BindingFlags.Instance);
                if (prop == null) throw new InvalidOperationException("GrantMissionControlIndulgence property not found on TIFactionGoalState.");
                getter = prop.GetGetMethod();
                if (getter == null || getter.DeclaringType != typeof(GoalBase) || getter.ReturnType != typeof(bool))
                    throw new InvalidOperationException("Unexpected GrantMissionControlIndulgence getter shape.");

                // If a future game version overrides the getter on these goal types, a base-class
                // patch would no longer reach them. Detect that and refuse to silently do nothing.
                PropertyInfo invProp = typeof(Invade).GetProperty("GrantMissionControlIndulgence", BindingFlags.Public | BindingFlags.Instance);
                PropertyInfo trProp = typeof(Transport).GetProperty("GrantMissionControlIndulgence", BindingFlags.Public | BindingFlags.Instance);
                if (invProp != null && invProp.DeclaringType != typeof(GoalBase))
                    throw new InvalidOperationException("FactionGoal_InvadeEarth now overrides GrantMissionControlIndulgence; base patch would not apply.");
                if (trProp != null && trProp.DeclaringType != typeof(GoalBase))
                    throw new InvalidOperationException("FactionGoal_TransportCouncilorsWithFleet now overrides GrantMissionControlIndulgence; base patch would not apply.");

                harmony = new Harmony(Owner);
                harmony.Patch(getter, postfix: PostfixMethod());
                ready = true;
                status = "READY - invasion goals ignore the generic MC gate";
            }
            catch (Exception e)
            {
                ready = false;
                status = "INACTIVE: " + e.Message;
                m.Logger.Error(e.ToString());
                if (harmony != null && getter != null)
                {
                    try { harmony.Unpatch(getter, HarmonyPatchType.All, Owner); }
                    catch (Exception x) { m.Logger.Error(x.Message); }
                }
            }
            return true;
        }

        internal static bool Toggle(UnityModManager.ModEntry m, bool on)
        {
            enabled = on;
            return true;
        }

        // Postfix on the virtual base getter. InvadeEarth / Transport do not override it,
        // so the callvirt dispatch lands here; we flip the result to true for those types.
        // All other goal types keep the original result (false), and FoundHab/BuildHab use
        // their own overridden getters which are not patched.
        public static void IndulgencePostfix(GoalBase __instance, ref bool __result)
        {
            if (!enabled || !ready || __instance == null) return;
            if (__instance is Invade)
            {
                __result = true;
                invadeHits++;
            }
            else if (__instance is Transport)
            {
                if (exemptTransport)
                {
                    __result = true;
                    transportHits++;
                }
            }
            else
            {
                otherCalls++;
            }
        }

        static void Config(bool save)
        {
            try
            {
                string path = System.IO.Path.Combine(entry.Path, "invasion_config.txt");
                if (save)
                {
                    System.IO.File.WriteAllText(path, exemptTransport ? "1" : "0");
                }
                else if (System.IO.File.Exists(path))
                {
                    string text = System.IO.File.ReadAllText(path).Trim();
                    exemptTransport = text != "0";
                }
            }
            catch (Exception e) { message = e.Message; }
        }

        internal static void Draw(UnityModManager.ModEntry m)
        {
            GUILayout.Label("TI Invasion MC Indulgence 1.0.0 | " + (enabled ? status : "OFF"));
            GUILayout.Label("Lets alien InvadeEarth goals build assault ships even when fleet MC usage exceeds MC income.");
            bool newTransport = GUILayout.Toggle(exemptTransport, "Also exempt councilor transport goals (resumes councilor delivery)");
            if (newTransport != exemptTransport) { exemptTransport = newTransport; Config(true); }
            GUILayout.Label("InvadeEarth indulgence grants: " + invadeHits);
            GUILayout.Label("Transport indulgence grants: " + transportHits);
            GUILayout.Label("Other goal getter calls seen: " + otherCalls);
            GUILayout.Label("If grant counters stay at 0 while invasion goals exist, the patch is not reaching the getter.");
            if (GUILayout.Button("Reset counters")) { invadeHits = 0; transportHits = 0; otherCalls = 0; }
            GUILayout.Label(message);
        }
    }
}