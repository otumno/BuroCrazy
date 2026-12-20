using System.Collections.Generic;
using Managers;
using UnityEngine;

[RequireComponent(typeof(SpriteRenderer))]
public sealed class OfficeDecoration : MonoBehaviour
{
    private static readonly List<OfficeDecoration> all = new();
    private bool broken;
    private SpriteRenderer art;
    private Quaternion upright;
    private Color tint;

    private void Awake()
    {
        art = GetComponent<SpriteRenderer>();
        upright = transform.localRotation;
        tint = art.color;
    }

    private void OnEnable() => all.Add(this);
    private void OnDisable() => all.Remove(this);

    public static void RestoreAll()
    {
        foreach (var item in all)
        {
            item.broken = false;
            item.transform.localRotation = item.upright;
            item.art.color = item.tint;
        }
    }

    public static float StressFactor(Vector2 position)
    {
        float factor = 1f;
        foreach (var item in all)
            if (Vector2.Distance(position, item.transform.position) < 3f)
                factor += item.broken ? .15f : -.1f;
        return Mathf.Clamp(factor, .7f, 1.5f);
    }

    public static bool TryBreak(Vector2 position)
    {
        OfficeDecoration closest = null;
        float range = 1.8f;
        foreach (var item in all)
        {
            if (item.broken) continue;
            float distance = Vector2.Distance(position, item.transform.position);
            if (distance > range) continue;
            range = distance;
            closest = item;
        }
        if (closest == null || PlayerWallet.Instance == null) return false;
        closest.broken = true;
        closest.transform.localRotation = closest.upright * Quaternion.Euler(0, 0, 72f);
        closest.art.color = new Color(.56f, .43f, .36f);
        PlayerWallet.Instance.AddMoney(-50, UI.GameText.Get("ledger.broken_plant"));
        return true;
    }
}
