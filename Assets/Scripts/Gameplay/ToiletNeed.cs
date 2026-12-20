public static class ToiletNeed
{
    // Use elapsed simulation time so delayed coroutine ticks don't dilute the minute probability.
    public static float Chance(bool weakBladder, float seconds) =>
        1f - UnityEngine.Mathf.Pow(weakBladder ? .99f : .9f, weakBladder ? seconds : seconds / 60f);
    public static float Cooldown(bool weakBladder) => weakBladder ? 30f : 120f;
}
