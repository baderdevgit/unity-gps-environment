using UnityEditor;

// Holds script reloads back until Play mode ends, so changed scripts take effect
// when you stop playing instead of in the middle of a session.
//
// A reload during Play doesn't restart anything: Start() isn't called again, so
// whatever it set up is simply gone. ColliderOutline loses its colliders and stops
// checking for collisions, and DataReceiver's UDP thread dies, all with no error.
[InitializeOnLoad]
internal static class HoldScriptReloadDuringPlay
{
    // SessionState rather than a static field: it has to pair each lock with exactly
    // one unlock, and a static would be reset by any reload that got in first.
    private const string HeldKey = "HoldScriptReloadDuringPlay.Held";

    static HoldScriptReloadDuringPlay()
    {
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
    }

    private static void OnPlayModeStateChanged(PlayModeStateChange change)
    {
        bool held = SessionState.GetBool(HeldKey, false);

        if (change == PlayModeStateChange.EnteredPlayMode && !held)
        {
            EditorApplication.LockReloadAssemblies();
            SessionState.SetBool(HeldKey, true);
        }
        else if (change == PlayModeStateChange.ExitingPlayMode && held)
        {
            SessionState.SetBool(HeldKey, false);
            EditorApplication.UnlockReloadAssemblies();
        }
    }
}
