using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace SailwindPerformance
{
    /// <summary>
    /// Every place on a shop's shelves asks each frame whether its thing is sold and whether it is night. Once the thing
    /// is out it rests, and is looked at a few times a second instead; restocking is left to the game.
    /// </summary>
    internal static class Shops
    {
        // Every place is looked at about this often (s).
        private const float Round = 0.25f;

        private static readonly List<ShopItemSpawner> Places = new List<ShopItemSpawner>();
        private static readonly HashSet<ShopItemSpawner> Resting = new HashSet<ShopItemSpawner>();
        private static readonly AccessTools.FieldRef<ShopItemSpawner, ShipItem> ItemOf = AccessTools.FieldRefAccess<ShopItemSpawner, ShipItem>("item");
        private static readonly AccessTools.FieldRef<ShopItemSpawner, bool> Stocked = AccessTools.FieldRefAccess<ShopItemSpawner, bool>("itemAvailableAtShop");
        private static int _next;
        private static float _due;

        internal static int Count => Places.Count;
        internal static int RestingCount => Resting.Count;

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.Method(typeof(ShopItemSpawner), "Start"), postfix: new HarmonyMethod(typeof(Shops), nameof(Started)));
            if (Plugin.Generation < 2) return;
            // Hot reloaded: those already in the world have started.
            foreach (ShopItemSpawner place in Resources.FindObjectsOfTypeAll<ShopItemSpawner>())
                if (place.gameObject.scene.IsValid()) Started(place);
        }

        private static void Started(ShopItemSpawner __instance)
        {
            if (!Places.Contains(__instance)) Places.Add(__instance);
        }

        internal static void Clear()
        {
            foreach (ShopItemSpawner place in Resting)
                if (place) place.enabled = true;
            Resting.Clear();
        }

        internal static void Update()
        {
            if (!Plugin.RestShops.Value)
            {
                if (Resting.Count > 0) Clear();
                return;
            }
            if (Places.Count == 0 || !Sun.sun) return;
            float time = Sun.sun.localTime;
            bool night = time > 18f || time < 7f;
            _due += Places.Count * Mathf.Min(Time.unscaledDeltaTime / Round, 1f);
            for (; _due >= 1f && Places.Count > 0; _due -= 1f)
            {
                if (_next >= Places.Count) _next = 0;
                ShopItemSpawner place = Places[_next];
                if (!place)
                {
                    Resting.Remove(place);
                    Places[_next] = Places[Places.Count - 1];
                    Places.RemoveAt(Places.Count - 1);
                    continue;
                }
                bool idle = Idle(place, night);
                if (idle && place.enabled)
                {
                    place.enabled = false;
                    Resting.Add(place);
                }
                else if (!idle && Resting.Remove(place))
                    place.enabled = true;
                _next++;
            }
        }

        // The game's own update would come to nothing.
        private static bool Idle(ShopItemSpawner place, bool night)
        {
            if (!Stocked(place)) return false;
            ShipItem item = ItemOf(place);
            return !item || !item.sold && (place.availableAtNight || item.gameObject.activeInHierarchy != night);
        }
    }
}
