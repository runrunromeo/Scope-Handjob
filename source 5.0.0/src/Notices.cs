using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT.Communications;
using UnityEngine;

namespace ScopeHandjob
{
    /// <summary>
    /// Short in-game notices (bottom-right, the game's own notification) in the game's language (user 2026-12-06:
    /// a refused scope / sight use near a wall tells the player why). Every language Tarkov ships; others get English.
    /// </summary>
    internal static class Notices
    {
        // Gun pushed back by a wall: scope / sight use refused (WallGuard).
        private static readonly Dictionary<string, string> TooCloseToWall = new Dictionary<string, string>
        {
            // User 2026-12-06: "obstacle", not "wall" (not only walls push the gun back).
            { "en", "Too close to the obstacle to operate the sight" },
            { "ru", "Слишком близко к препятствию, чтобы управлять прицелом" },
            { "ch", "离障碍物太近，无法操作瞄具" },
            { "cz", "Příliš blízko překážky na ovládání zaměřovače" },
            { "es", "Demasiado cerca del obstáculo para manejar la mira" },
            { "es-mx", "Demasiado cerca del obstáculo para manejar la mira" },
            { "fr", "Trop près de l'obstacle pour manipuler la visée" },
            { "ge", "Zu nah am Hindernis, um das Visier zu bedienen" },
            { "hu", "Túl közel vagy az akadályhoz az irányzék kezeléséhez" },
            { "it", "Troppo vicino all'ostacolo per usare il mirino" },
            { "jp", "障害物に近すぎて照準器を操作できない" },
            { "kr", "장애물에 너무 가까워 조준경을 조작할 수 없습니다" },
            { "pl", "Zbyt blisko przeszkody, by obsługiwać celownik" },
            { "po", "Perto demais do obstáculo para operar a mira" },
            { "ro", "Prea aproape de obstacol pentru a folosi dispozitivul de ochire" },
            { "sk", "Príliš blízko prekážky na ovládanie zameriavača" },
            { "tu", "Nişangâhı kullanmak için engele çok yakınsın" },
        };

        private static float wallShownAt = -10f;
        private static readonly ErrorGate noticeErrors = new ErrorGate("showing a notice");

        /// <summary>The wall notice, at most once every 2 s (a scroll sends many ticks).</summary>
        internal static void WallRefused()
        {
            if (Time.time - wallShownAt < 2f) return;
            wallShownAt = Time.time;
            Show(Pick(TooCloseToWall));
        }

        private static string Pick(Dictionary<string, string> texts)
        {
            string language = Language();
            if (language != null && texts.TryGetValue(language, out string text)) return text;
            return texts["en"];
        }

        /// <summary>The game's language setting ("en", "ru", "ch", "es-mx", ...), or null.</summary>
        private static string Language()
        {
            try
            {
                var settings = Singleton<EFT.Settings.SettingsManager>.Instance;
                string value = settings?.Game?.Settings?.Language?.Value;
                return string.IsNullOrEmpty(value) ? null : value.Trim().ToLowerInvariant();
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static void Show(string text)
        {
            try
            {
                NotificationManager.DisplayWarningNotification(text, ENotificationDurationType.Default);
            }
            catch (Exception error)
            {
                noticeErrors.Fault(error);
            }
        }
    }
}
