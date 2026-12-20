using UnityEngine;

// The rack supplies a separate tool for each user. Only a stain is reserved.
public sealed class MopStation : MonoBehaviour
{
    public static MopStation Instance { get; private set; }
    private Texture2D texture;
    private Sprite mop, rack;

    private void Awake()
    {
        Instance = this;
        texture = new Texture2D(36, 32, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
        texture.SetPixels32(new Color32[36 * 32]);
        Color32 ink = new(51, 35, 29, 255), wood = new(185, 113, 56, 255), light = new(246, 199, 110, 255);
        Color32 blue = new(61, 110, 114, 255), cotton = new(218, 234, 213, 255);
        void RectPixels(int x, int y, int w, int h, Color32 color)
        {
            for (int i = x; i < x + w; i++)
                for (int j = y; j < y + h; j++) texture.SetPixel(i, j, color);
        }
        RectPixels(15, 2, 21, 6, ink);
        RectPixels(16, 3, 19, 4, wood);
        RectPixels(16, 6, 19, 1, light);
        RectPixels(16, 8, 3, 13, ink);
        RectPixels(32, 8, 3, 13, ink);
        RectPixels(15, 17, 21, 5, ink);
        RectPixels(16, 18, 19, 3, wood);
        for (int n = 0; n < 4; n++)
        {
            int x = n == 0 ? 6 : 11 + n * 7;
            int y = n == 0 ? 0 : 4;
            int w = n == 0 ? 6 : 3;
            RectPixels(x-1,y+4,3,23,ink);
            RectPixels(x,y+5,1,21,light);
            RectPixels(x-w,y+1,w*2+1,5,ink);
            RectPixels(x-w+1,y+2,w*2-1,3,blue);
            for (int i = x-w+1; i < x+w; i+=2) RectPixels(i,y+(i%3==0?1:0),1,4,cotton);
        }
        texture.Apply(false, true);
        mop = Sprite.Create(texture, new Rect(0,0,13,28), new Vector2(.5f,.5f), 30);
        rack = Sprite.Create(texture, new Rect(15,0,21,32), new Vector2(.5f,.25f), 28);
        Draw(transform, rack, "Mop rack");
    }

    private static Transform Draw(Transform owner, Sprite sprite, string label)
    {
        var renderer = new GameObject(label).AddComponent<SpriteRenderer>();
        renderer.transform.SetParent(owner, false);
        renderer.sprite = sprite;
        renderer.sortingLayerName = "Personas";
        renderer.sortingOrder = 8;
        return renderer.transform;
    }

    public Transform Take(Transform owner)
    {
        var handle = Draw(owner, mop, "Mop");
        handle.localPosition = new Vector3(.3f, .08f, 0f);
        handle.localRotation = Quaternion.Euler(0,0,16f);
        return handle;
    }

    public bool Contains(Vector2 click) =>
        Mathf.Abs(click.x - transform.position.x) <= .48f &&
        Mathf.Abs(click.y - transform.position.y - .28f) <= .63f;

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        Release(rack);
        Release(mop);
        Release(texture);
    }

    private static void Release(Object item)
    {
        if (item == null) return;
        if (Application.isPlaying) Destroy(item);
        else DestroyImmediate(item);
    }
}
