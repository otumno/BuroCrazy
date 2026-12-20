#if UNITY_EDITOR
using CinematicSystem;
using Managers;
using UnityEditor;

namespace BuroDebug
{
    public static class PlayModePreferences
    {
        private const string TutorialKey = "BuroCrazy.PlayMode.SkipTutorial";
        private const string CreationKey = "BuroCrazy.PlayMode.SkipCharacterCreation";

        public static bool SkipTutorial
        {
            get => EditorPrefs.GetBool(TutorialKey, false);
            set => EditorPrefs.SetBool(TutorialKey, value);
        }

        public static bool SkipCharacterCreation
        {
            get => EditorPrefs.GetBool(CreationKey, false);
            set => EditorPrefs.SetBool(CreationKey, value);
        }

        public static void SkipFirstDayTutorial(SaveData data)
        {
            // Seed the new slot before its first load so a restart doesn't replay the introduction.
            data.cinematicTriggerStates ??= new();
            var intro = data.cinematicTriggerStates.Find(t => t.id == "Tutorial_Day1");
            if (intro == null)
            {
                intro = new SerializableTriggerState { id = "Tutorial_Day1" };
                data.cinematicTriggerStates.Add(intro);
            }
            intro.hasCompleted = true;

            // The first district normally comes from the tutorial quest. Without it there are no visitors.
            if (data.unlockedRegions is { Count: > 0 } ||
                MainUIManager.GetPendingDirectorInitialState()?.unlockedRegions is { Count: > 0 }) return;
            data.unlockedRegions = new() { new RegionSaveData { regionID = "SLUMS", daysOwned = 1 } };
        }
    }
}
#endif
