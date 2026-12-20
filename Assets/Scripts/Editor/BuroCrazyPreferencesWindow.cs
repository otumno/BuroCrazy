using BuroDebug;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public sealed class BuroCrazyPreferencesWindow : EditorWindow
{
    [MenuItem("BuroCrazy/Preferences")]
    private static void Open()
    {
        var window = GetWindow<BuroCrazyPreferencesWindow>("BuroCrazy Preferences");
        window.minSize = new Vector2(280, 70);
    }

    public void CreateGUI()
    {
        var list = new ScrollView(ScrollViewMode.Vertical);
        list.style.flexGrow = 1;
        list.contentContainer.style.paddingTop = 8;
        list.contentContainer.style.paddingLeft = 8;
        rootVisualElement.Add(list);

        void AddToggle(string text, bool initial, System.Action<bool> save)
        {
            var toggle = new UnityEngine.UIElements.Toggle { text = text };
            toggle.SetValueWithoutNotify(initial);
            toggle.RegisterValueChangedCallback(change => save(change.newValue));
            list.Add(toggle);
        }

        AddToggle("Пропустить обучение", PlayModePreferences.SkipTutorial,
            value => PlayModePreferences.SkipTutorial = value);
        AddToggle("Пропустить создание персонажа", PlayModePreferences.SkipCharacterCreation,
            value => PlayModePreferences.SkipCharacterCreation = value);
    }
}
