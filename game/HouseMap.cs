// ============================================================================
//  HouseMap.cs — геометрія, колізії, текстури та навігація будинку
//  Raylib-cs 7.x (Raylib 5.5), .NET 8, <ImplicitUsings>enable</ImplicitUsings>
//
//  СИСТЕМА КООРДИНАТ (Raylib): X — захід->схід, Y — вгору, Z — південь->північ.
//  Фасад з головними дверима дивиться на ПІВДЕНЬ (стіна Z = 0). Двір на півночі (Z > 16).
//  Рівні (Y підлоги):  SubBasement -5.8 | Basement -3.2 | Ground 0 | Second 3.2 | Attic 6.4
//  Висота поверху 3.0 м + плита 0.2 м. Одиниці — метри.
//
//  ПЛАН (вигляд зверху, Z вгору):
//   Ground:  [Вітальня 0-8 x 0-10][Хол 8-12 x 0-16][Їдальня 12-20 x 0-8]
//            [Бічна кімната зі сходами у підвал 0-8 x 10-16][Кухня 12-20 x 8-16] -> двір (Z>16)
//   Second:  [Спальня 1 0-8 x 0-8][Коридор 8-12 x 0-12][Ванна 12-20 x 0-8]
//            [Запасна W 0-8 x 8-16][Запасна E 12-20 x 8-12][Дитяча 8-12 x 12-16][Таємна 12-20 x 12-16]
//   Attic:   гільйотина (0-6 x 9-16), суцільна підлога, клітка з вороном (14-20 x 0-3)
//   Basement:[Основний 0-12 x 0-16][Гараж 12-20 x 0-16] + таємна кімната (SubBasement 0-6 x 0-6.8)
// ============================================================================
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Raylib_cs;

namespace StealthHorror;

// ----------------------------------------------------------------------------
//  Базові типи
// ----------------------------------------------------------------------------
public enum FloorId { SubBasement = 0, Basement = 1, Ground = 2, Second = 3, Attic = 4, Outdoor = 5 }

public enum Tex { Wallpaper, WallpaperGreen, WallpaperKids, Planks, PlanksDark, Concrete, Plaster, Tile, Stone, Dirt, Metal, Beam, Count }

public enum LockKind { None, Key, Padlock, Code }

public enum FurnitureType
{
    Bed, Nightstand, Wardrobe, WardrobeSecret, Chest, Crib, Sink, Bathtub, Shelf, Fireplace, Piano, Sofa,
    Table, Counter, Microwave, Fridge, Clock, Safe, Furnace, Car, Workbench, SaunaBench, CrossbowTable,
    Guillotine, RavenCage, Crate, Well, Hatch
}

public readonly record struct Rect4(float X0, float Z0, float X1, float Z1)
{
    public bool Contains(float x, float z) => x >= X0 && x <= X1 && z >= Z0 && z <= Z1;
    public Vector2 Center => new((X0 + X1) * 0.5f, (Z0 + Z1) * 0.5f);
}

public sealed class SolidBox
{
    public BoundingBox Bounds;
    public Tex Top, Side, Bottom;
    public float Tile = 1.2f;
    public bool Collides = true;
    public FloorId Floor;
    public string Tag = "";
    public Vector3 Center => (Bounds.Min + Bounds.Max) * 0.5f;
}

/// <summary>Поверхня, по якій можна ходити (підлога, місток, дошка). Дірки в підлозі = відсутність патча.</summary>
public sealed class FloorPatch
{
    public Rect4 Rect;
    public float Y;
    public FloorId Floor;
    public bool Creaky;      // скриплива дошка — шум при наступанні
    public bool Breakable;   // гнила дошка — ламається під гравцем
    public bool Broken;
    public string Tag = "";
    public bool Contains(float x, float z) => !Broken && Rect.Contains(x, z);
}

public sealed class Opening
{
    public float A, B, Height = 2.2f;
    public DoorDef? Door;
}

public sealed class DoorDef
{
    public string Id = "";
    public FloorId Floor;
    public float BaseY;
    public bool AlongX;          // true: стіна йде вздовж X (отвір займає діапазон X)
    public float Fixed;          // координата стіни по іншій осі
    public float A, B;           // межі отвору по осі стіни
    public bool HingeAtStart = true;
    public int SwingSign = 1;
    public float Height = 2.2f;
    public LockKind Lock = LockKind.None;
    public string? KeyId;        // яким предметом відчиняється
    public bool Hidden;          // таємний прохід (перекритий шафою)
    public float Open;           // 0 = зачинені, 1 = відчинені (анімує Program/ItemsAndPuzzles)
    public Tex Texture = Tex.PlanksDark;

    public float Width => B - A;
    public bool Blocks => Open < 0.5f;
    public Vector3 Hinge => AlongX
        ? new Vector3(HingeAtStart ? A : B, BaseY, Fixed)
        : new Vector3(Fixed, BaseY, HingeAtStart ? A : B);
    public float BaseAngle => AlongX ? (HingeAtStart ? 0f : 180f) : (HingeAtStart ? -90f : 90f);
    public BoundingBox ClosedBounds => AlongX
        ? new BoundingBox(new Vector3(A, BaseY, Fixed - 0.06f), new Vector3(B, BaseY + Height, Fixed + 0.06f))
        : new BoundingBox(new Vector3(Fixed - 0.06f, BaseY, A), new Vector3(Fixed + 0.06f, BaseY + Height, B));
    public Vector3 Center
    {
        get { var b = ClosedBounds; return (b.Min + b.Max) * 0.5f; }
    }
}

public sealed class StairRun
{
    public string Id = "";
    public FloorId LowerFloor;
    public Vector3 Bottom, Top;
    public float Width;
    public bool Solid;
    public int Steps;
    public Vector2 Dir;      // одиничний горизонтальний напрямок (X, Z) від низу до верху
    public float Length;

    public StairRun(string id, FloorId lower, Vector3 bottom, Vector3 top, float width, bool solid, int steps)
    {
        Id = id; LowerFloor = lower; Bottom = bottom; Top = top; Width = width; Solid = solid; Steps = steps;
        var d = new Vector2(top.X - bottom.X, top.Z - bottom.Z);
        Length = d.Length();
        Dir = d / Length;
    }

    private (float along, float lat) Local(float x, float z)
    {
        float dx = x - Bottom.X, dz = z - Bottom.Z;
        return (dx * Dir.X + dz * Dir.Y, -dx * Dir.Y + dz * Dir.X);
    }

    public bool Contains(float x, float z)
    {
        var (a, l) = Local(x, z);
        return a >= 0f && a <= Length && MathF.Abs(l) <= Width * 0.5f;
    }

    public float HeightAt(float x, float z)
    {
        var (a, _) = Local(x, z);
        float t = Math.Clamp(a / Length, 0f, 1f);
        return Bottom.Y + (Top.Y - Bottom.Y) * t;
    }
}

public sealed class LadderDef
{
    public string Id = "";
    public Vector3 Pos;          // центр драбини (XZ), Y = низ
    public float YBottom, YTop;
    public Vector2 Facing;       // куди дивиться гравець, коли лізе
}

public sealed class Furniture
{
    public string Id = "";
    public FurnitureType Type;
    public FloorId Floor;
    public Vector3 Pos;          // центр основи
    public float RotY;           // градуси; "перед" меблів (+Z моделі) повертається на RotY
    public Vector3 Size;         // локальні розміри: X ширина, Y висота, Z глибина
    public float Elev;           // висота над підлогою (мікрохвильовка на тумбі)
    public bool Hideable;
    public bool Collides = true;
    public string? ModelFile;
    public Model? Model;
    public Tex Texture = Tex.PlanksDark;
    public BoundingBox Bounds;

    public Vector3 Front
    {
        get
        {
            float r = RotY * MathF.PI / 180f;
            return new Vector3(MathF.Sin(r), 0f, MathF.Cos(r));
        }
    }

    /// <summary>Точка перед меблем, звідки гравець/ворог взаємодіє або заглядає всередину.</summary>
    public Vector3 EntryPoint => Pos + Front * (Size.Z * 0.5f + 0.65f);

    /// <summary>Позиція "всередині" (під ліжком / у шафі).</summary>
    public Vector3 HidePoint => Pos + new Vector3(0f, 0f, 0f);

    public void RecomputeBounds()
    {
        bool swap = MathF.Abs(MathF.Sin(RotY * MathF.PI / 180f)) > 0.7f;
        float w = swap ? Size.Z : Size.X, d = swap ? Size.X : Size.Z;
        Bounds = new BoundingBox(new Vector3(Pos.X - w * 0.5f, Pos.Y + Elev, Pos.Z - d * 0.5f),
                                 new Vector3(Pos.X + w * 0.5f, Pos.Y + Elev + Size.Y, Pos.Z + d * 0.5f));
    }
}

public sealed class Waypoint
{
    public int Index;
    public string Id = "";
    public FloorId Floor;
    public Vector3 Pos;
    public readonly List<int> Links = new();
}

public sealed class RoomInfo
{
    public string Name = "";
    public FloorId Floor;
    public Rect4 Rect;
    public float Y;
}

public sealed class ItemSpawn
{
    public string Item = "";
    public string Where = "";
    public FloorId Floor;
    public Vector3 Pos;
    public bool Noisy;      // підняття з цього місця створює шум (крук у клітці)
}

// ----------------------------------------------------------------------------
//  Процедурні текстури (без зовнішніх файлів)
// ----------------------------------------------------------------------------
public static class HouseTextures
{
    private static readonly Texture2D[] _t = new Texture2D[(int)Tex.Count];
    private static bool _loaded;

    public static Texture2D Get(Tex t) => _t[(int)t];

    public static void Load(int size = 256)
    {
        if (_loaded) return;
        _t[(int)Tex.Wallpaper] = Make(size, (u, v) => Wallpaper(u, v, C(196, 178, 138), C(142, 118, 84), 11));
        _t[(int)Tex.WallpaperGreen] = Make(size, (u, v) => Wallpaper(u, v, C(116, 138, 104), C(70, 92, 66), 23));
        _t[(int)Tex.WallpaperKids] = Make(size, (u, v) => Wallpaper(u, v, C(214, 196, 130), C(176, 140, 120), 37));
        _t[(int)Tex.Planks] = Make(size, (u, v) => Planks(u, v, C(40, 26, 16), C(118, 84, 52), 6, 5));
        _t[(int)Tex.PlanksDark] = Make(size, (u, v) => Planks(u, v, C(22, 14, 9), C(74, 48, 28), 6, 9));
        _t[(int)Tex.Concrete] = Make(size, Concrete);
        _t[(int)Tex.Plaster] = Make(size, Plaster);
        _t[(int)Tex.Tile] = Make(size, TileFloor);
        _t[(int)Tex.Stone] = Make(size, StoneBlocks);
        _t[(int)Tex.Dirt] = Make(size, DirtGrass);
        _t[(int)Tex.Metal] = Make(size, RustyMetal);
        _t[(int)Tex.Beam] = Make(size, (u, v) => Planks(u, v, C(18, 12, 8), C(58, 38, 22), 2, 3));
        _loaded = true;
    }

    public static void Unload()
    {
        if (!_loaded) return;
        for (int i = 0; i < _t.Length; i++) Raylib.UnloadTexture(_t[i]);
        _loaded = false;
    }

    private static Texture2D Make(int size, Func<float, float, Color> f)
    {
        Image img = Raylib.GenImageColor(size, size, C(0, 0, 0));
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                Raylib.ImageDrawPixel(ref img, x, y, f((x + 0.5f) / size, (y + 0.5f) / size));
        Texture2D tex = Raylib.LoadTextureFromImage(img);
        Raylib.UnloadImage(img);
        Raylib.SetTextureWrap(tex, TextureWrap.Repeat);
        Raylib.GenTextureMipmaps(ref tex);
        Raylib.SetTextureFilter(tex, TextureFilter.Trilinear);
        return tex;
    }

    // ----- кольори -----
    public static Color C(int r, int g, int b, int a = 255) =>
        new Color((byte)Math.Clamp(r, 0, 255), (byte)Math.Clamp(g, 0, 255), (byte)Math.Clamp(b, 0, 255), (byte)Math.Clamp(a, 0, 255));

    private static Color Mix(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return C((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    private static Color Scale(Color c, float k) => C((int)(c.R * k), (int)(c.G * k), (int)(c.B * k), c.A);

    // ----- періодичний value-noise (текстури тайляться без швів) -----
    private static float Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393) + (uint)(y * 668265263) + (uint)(seed * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / 16777215f;
        }
    }

    private static int Mod(int a, int m) => ((a % m) + m) % m;

    private static float VNoise(float x, float y, int px, int py, int seed)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        fx = fx * fx * (3f - 2f * fx);
        fy = fy * fy * (3f - 2f * fy);
        int xa = Mod(x0, px), xb = Mod(x0 + 1, px), ya = Mod(y0, py), yb = Mod(y0 + 1, py);
        float a = Hash(xa, ya, seed), b = Hash(xb, ya, seed), c = Hash(xa, yb, seed), d = Hash(xb, yb, seed);
        float top = a + (b - a) * fx, bot = c + (d - c) * fx;
        return top + (bot - top) * fy;
    }

    /// <summary>Фрактальний шум; u,v ∈ [0,1); fx,fy — базова кількість періодів по осях.</summary>
    private static float Fbm(float u, float v, int fx, int fy, int oct, int seed)
    {
        float sum = 0f, amp = 0.5f, norm = 0f;
        int px = fx, py = fy;
        for (int o = 0; o < oct; o++)
        {
            sum += amp * VNoise(u * px, v * py, px, py, seed + o * 17);
            norm += amp; amp *= 0.5f; px *= 2; py *= 2;
        }
        return sum / norm;
    }

    // ----- конкретні текстури -----
    private static Color Wallpaper(float u, float v, Color a, Color b, int seed)
    {
        float stripe = 0.5f + 0.5f * MathF.Sin(u * MathF.PI * 2f * 6f);
        float fu = (u * 6f) % 1f - 0.5f, fv = (v * 6f) % 1f - 0.5f;
        float motif = (fu * fu + fv * fv) < 0.018f ? 1f : 0f;
        Color c = Mix(a, b, stripe * 0.55f + motif * 0.35f);
        float stain = Fbm(u, v, 3, 3, 5, seed);
        float damp = Fbm(u, v, 2, 2, 4, seed + 9);
        c = Scale(c, 0.55f + 0.7f * stain);
        if (damp > 0.66f) c = Mix(c, C(118, 110, 98), (damp - 0.66f) * 6f);   // облущена шпалера
        float streak = Fbm(u, v, 24, 1, 2, seed + 3);                          // вертикальні патьоки
        return Scale(c, 0.82f + 0.35f * streak);
    }

    private static Color Planks(float u, float v, Color dark, Color mid, int rows, int seed)
    {
        float rv = v * rows;
        int row = (int)rv;
        float lv = rv - row;
        float seam = (lv < 0.05f || lv > 0.95f) ? 0.35f : 1f;
        float uu = u + Hash(row, 0, seed);
        uu -= MathF.Floor(uu);
        float grain = Fbm(uu, lv, 2, 24, 4, seed + row);
        float tint = 0.7f + 0.5f * Hash(row, 1, seed);
        Color c = Scale(Mix(dark, mid, grain), tint * seam);
        if (MathF.Abs(uu - 0.5f) < 0.004f) c = Scale(c, 0.4f);                 // торець дошки
        float wear = Fbm(u, v, 4, 4, 4, seed + 77);
        return Scale(c, 0.75f + 0.5f * wear);
    }

    private static Color Concrete(float u, float v)
    {
        float n = Fbm(u, v, 6, 6, 5, 41);
        float stain = Fbm(u, v, 2, 2, 4, 45);
        float pit = Hash((int)(u * 256), (int)(v * 256), 43) > 0.985f ? 0.55f : 1f;
        float g = (92 + 70 * n) * (0.65f + 0.5f * stain) * pit;
        return C((int)g, (int)(g * 0.98f), (int)(g * 0.94f));
    }

    private static Color Plaster(float u, float v)
    {
        float n = Fbm(u, v, 5, 5, 5, 51);
        float crack = 1f - MathF.Abs(2f * Fbm(u, v, 3, 3, 4, 53) - 1f);
        Color c = Scale(C(190, 184, 168), 0.6f + 0.5f * n);
        if (crack > 0.955f) c = Scale(c, 0.35f);
        float damp = Fbm(u, v, 2, 2, 3, 57);
        return damp > 0.62f ? Mix(c, C(96, 88, 70), (damp - 0.62f) * 4f) : c;
    }

    private static Color TileFloor(float u, float v)
    {
        float gu = (u * 4f) % 1f, gv = (v * 4f) % 1f;
        bool grout = gu < 0.04f || gu > 0.96f || gv < 0.04f || gv > 0.96f;
        bool white = (((int)(u * 4f) + (int)(v * 4f)) & 1) == 0;
        float grime = 0.55f + 0.6f * Fbm(u, v, 4, 4, 5, 61);
        Color c = grout ? C(60, 56, 50) : (white ? C(176, 172, 160) : C(36, 40, 38));
        return Scale(c, grime);
    }

    private static Color StoneBlocks(float u, float v)
    {
        const int rows = 4;
        float rv = v * rows;
        int row = (int)rv;
        float lv = rv - row;
        float uu = u * 3f + (row % 2) * 0.5f;
        int col = (int)MathF.Floor(uu);
        float lu = uu - col;
        bool mortar = lv < 0.06f || lv > 0.94f || lu < 0.04f || lu > 0.96f;
        float tint = 0.6f + 0.6f * Hash(col, row, 71);
        float n = Fbm(u, v, 8, 8, 4, 73);
        Color c = mortar ? C(60, 58, 52) : Scale(C(120, 116, 106), tint * (0.7f + 0.5f * n));
        return c;
    }

    private static Color DirtGrass(float u, float v)
    {
        float n = Fbm(u, v, 4, 4, 5, 81);
        float g = Fbm(u, v, 3, 3, 4, 83);
        Color dirt = Scale(C(84, 62, 40), 0.55f + 0.8f * n);
        Color grass = Scale(C(52, 74, 34), 0.5f + 0.8f * n);
        Color c = Mix(dirt, grass, (g - 0.48f) * 6f);
        if (Hash((int)(u * 256), (int)(v * 256), 85) > 0.97f) c = Scale(c, 0.6f);
        return c;
    }

    private static Color RustyMetal(float u, float v)
    {
        float n = Fbm(u, v, 5, 5, 5, 91);
        float r = Fbm(u, v, 3, 3, 4, 93);
        Color metal = Scale(C(70, 74, 78), 0.6f + 0.7f * n);
        Color rust = Scale(C(140, 70, 30), 0.6f + 0.7f * n);
        return Mix(metal, rust, (r - 0.45f) * 5f);
    }
}

// ----------------------------------------------------------------------------
//  Малювання текстурованих паралелепіпедів з тайлінгом (rlgl)
// ----------------------------------------------------------------------------
public static class Gfx
{
    public static readonly Color White = new Color((byte)255, (byte)255, (byte)255, (byte)255);

    /// <summary>tile — скільки метрів світу займає одне повторення текстури.</summary>
    public static void DrawBox(BoundingBox bb, Tex top, Tex side, Tex bottom, float tile, Color tint)
    {
        float x0 = bb.Min.X, y0 = bb.Min.Y, z0 = bb.Min.Z, x1 = bb.Max.X, y1 = bb.Max.Y, z1 = bb.Max.Z;
        float su = (x1 - x0) / tile, sy = (y1 - y0) / tile, sz = (z1 - z0) / tile;

        // +Y
        Quad(top, tint, 1.00f, new Vector3(0, 1, 0),
            new Vector3(x0, y1, z0), new Vector3(x0, y1, z1), new Vector3(x1, y1, z1), new Vector3(x1, y1, z0),
            new Vector2(0, 0), new Vector2(0, sz), new Vector2(su, sz), new Vector2(su, 0));
        // -Y
        Quad(bottom, tint, 0.55f, new Vector3(0, -1, 0),
            new Vector3(x1, y0, z0), new Vector3(x1, y0, z1), new Vector3(x0, y0, z1), new Vector3(x0, y0, z0),
            new Vector2(su, 0), new Vector2(su, sz), new Vector2(0, sz), new Vector2(0, 0));
        // +Z
        Quad(side, tint, 0.85f, new Vector3(0, 0, 1),
            new Vector3(x0, y0, z1), new Vector3(x1, y0, z1), new Vector3(x1, y1, z1), new Vector3(x0, y1, z1),
            new Vector2(0, sy), new Vector2(su, sy), new Vector2(su, 0), new Vector2(0, 0));
        // -Z
        Quad(side, tint, 0.85f, new Vector3(0, 0, -1),
            new Vector3(x1, y0, z0), new Vector3(x0, y0, z0), new Vector3(x0, y1, z0), new Vector3(x1, y1, z0),
            new Vector2(0, sy), new Vector2(su, sy), new Vector2(su, 0), new Vector2(0, 0));
        // +X
        Quad(side, tint, 0.72f, new Vector3(1, 0, 0),
            new Vector3(x1, y0, z1), new Vector3(x1, y0, z0), new Vector3(x1, y1, z0), new Vector3(x1, y1, z1),
            new Vector2(0, sy), new Vector2(sz, sy), new Vector2(sz, 0), new Vector2(0, 0));
        // -X
        Quad(side, tint, 0.72f, new Vector3(-1, 0, 0),
            new Vector3(x0, y0, z0), new Vector3(x0, y0, z1), new Vector3(x0, y1, z1), new Vector3(x0, y1, z0),
            new Vector2(0, sy), new Vector2(sz, sy), new Vector2(sz, 0), new Vector2(0, 0));
    }

    private static void Quad(Tex t, Color c, float k, Vector3 n, Vector3 a, Vector3 b, Vector3 d, Vector3 e,
                             Vector2 ua, Vector2 ub, Vector2 ud, Vector2 ue)
    {
        Rlgl.SetTexture(HouseTextures.Get(t).Id);
        Rlgl.Begin(DrawMode.Quads);
        Rlgl.Color4ub((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k), c.A);
        Rlgl.Normal3f(n.X, n.Y, n.Z);
        Rlgl.TexCoord2f(ua.X, ua.Y); Rlgl.Vertex3f(a.X, a.Y, a.Z);
        Rlgl.TexCoord2f(ub.X, ub.Y); Rlgl.Vertex3f(b.X, b.Y, b.Z);
        Rlgl.TexCoord2f(ud.X, ud.Y); Rlgl.Vertex3f(d.X, d.Y, d.Z);
        Rlgl.TexCoord2f(ue.X, ue.Y); Rlgl.Vertex3f(e.X, e.Y, e.Z);
        Rlgl.End();
        Rlgl.SetTexture(0);
    }
}

// ============================================================================
//  HouseMap
// ============================================================================
public sealed class HouseMap
{
    // --- константи ---
    public const float WT = 0.1f;        // половина товщини стіни
    public const float H = 3.0f;         // висота поверху
    public const float SLAB = 0.2f;      // товщина плити
    public const float Y_SUB = -5.8f, Y_BASE = -3.2f, Y_GROUND = 0f, Y_SECOND = 3.2f, Y_ATTIC = 6.4f;

    // --- дані ---
    public readonly List<SolidBox> Solids = new();
    public readonly List<FloorPatch> Patches = new();
    public readonly List<DoorDef> Doors = new();
    public readonly List<StairRun> Stairs = new();
    public readonly List<LadderDef> Ladders = new();
    public readonly List<Furniture> Furnitures = new();
    public readonly List<Waypoint> Waypoints = new();
    public readonly List<RoomInfo> Rooms = new();
    public readonly List<ItemSpawn> ItemSpawns = new();
    public readonly Dictionary<string, Vector3> Anchors = new();
    public readonly List<Vector3> TrapSpots = new();      // де сторожиха ставить капкани
    public BoundingBox ExitZone;                          // зона перемоги за вхідними дверима

    private readonly Dictionary<string, int> _wpIndex = new();

    public DoorDef FrontDoor => Doors.First(d => d.Id == "Front");
    public IEnumerable<Furniture> HideSpots => Furnitures.Where(f => f.Hideable);

    public static FloorId FloorOf(float y) =>
        y < -4.5f ? FloorId.SubBasement : y < -1f ? FloorId.Basement : y < 1.6f ? FloorId.Ground :
        y < 4.8f ? FloorId.Second : FloorId.Attic;

    public static float FloorY(FloorId f) => f switch
    {
        FloorId.SubBasement => Y_SUB, FloorId.Basement => Y_BASE, FloorId.Ground => Y_GROUND,
        FloorId.Second => Y_SECOND, FloorId.Attic => Y_ATTIC, _ => 0f
    };

    // ------------------------------------------------------------------
    //  Побудова
    // ------------------------------------------------------------------
    public static HouseMap Build()
    {
        var h = new HouseMap();
        h.BuildGround();
        h.BuildSecond();
        h.BuildAttic();
        h.BuildBasement();
        h.BuildOutdoor();
        h.BuildFurniture();
        h.BuildItemSpawns();
        h.BuildWaypoints();
        h.BuildAnchors();
        return h;
    }

    // ---- примітиви побудови -------------------------------------------
    private SolidBox Box(FloorId f, float x0, float y0, float z0, float x1, float y1, float z1,
                         Tex top, Tex side, Tex bottom, float tile = 1.2f, bool collides = true, string tag = "")
    {
        var b = new SolidBox
        {
            Bounds = new BoundingBox(new Vector3(x0, y0, z0), new Vector3(x1, y1, z1)),
            Top = top, Side = side, Bottom = bottom, Tile = tile, Collides = collides, Floor = f, Tag = tag
        };
        Solids.Add(b);
        return b;
    }

    private static Opening Pass(float a, float b, float height = 2.4f) => new() { A = a, B = b, Height = height };

    private Opening MakeDoor(string id, FloorId f, float y0, bool alongX, float fixedC, float a, float b,
                             bool hingeStart = true, LockKind lk = LockKind.None, string? key = null,
                             bool hidden = false, float height = 2.2f, int swing = 1)
    {
        var d = new DoorDef
        {
            Id = id, Floor = f, BaseY = y0, AlongX = alongX, Fixed = fixedC, A = a, B = b,
            HingeAtStart = hingeStart, Lock = lk, KeyId = key, Hidden = hidden, Height = height, SwingSign = swing
        };
        Doors.Add(d);
        return new Opening { A = a, B = b, Height = height, Door = d };
    }

    /// <summary>Стіна завтовшки 0.2 м із отворами; кінці подовжуються на WT для чистих кутів.</summary>
    private void Wall(FloorId f, float y0, bool alongX, float fixedC, float a, float b, Tex tex,
                      float height = H, params Opening[] ops)
    {
        float cur = a - WT, hi = b + WT;
        foreach (var o in ops.OrderBy(o => o.A))
        {
            if (o.A > cur) Seg(f, y0, alongX, fixedC, cur, o.A, y0, y0 + height, tex);
            float top = y0 + o.Height;
            if (top < y0 + height) Seg(f, y0, alongX, fixedC, o.A, o.B, top, y0 + height, tex);   // перемичка
            cur = o.B;
        }
        if (hi > cur) Seg(f, y0, alongX, fixedC, cur, hi, y0, y0 + height, tex);
    }

    private void Seg(FloorId f, float y0, bool alongX, float fixedC, float s, float e, float ya, float yb, Tex tex)
    {
        if (alongX) Box(f, s, ya, fixedC - WT, e, yb, fixedC + WT, tex, tex, tex, 1.2f, true, "wall");
        else Box(f, fixedC - WT, ya, s, fixedC + WT, yb, e, tex, tex, tex, 1.2f, true, "wall");
    }

    private static List<Rect4> Subtract(Rect4 r, Rect4 h)
    {
        var res = new List<Rect4>();
        if (h.X1 <= r.X0 || h.X0 >= r.X1 || h.Z1 <= r.Z0 || h.Z0 >= r.Z1) { res.Add(r); return res; }
        if (h.X0 > r.X0) res.Add(new Rect4(r.X0, r.Z0, h.X0, r.Z1));
        if (h.X1 < r.X1) res.Add(new Rect4(h.X1, r.Z0, r.X1, r.Z1));
        float cx0 = Math.Max(r.X0, h.X0), cx1 = Math.Min(r.X1, h.X1);
        if (h.Z0 > r.Z0) res.Add(new Rect4(cx0, r.Z0, cx1, h.Z0));
        if (h.Z1 < r.Z1) res.Add(new Rect4(cx0, h.Z1, cx1, r.Z1));
        return res;
    }

    /// <summary>Підлога/плита з дірками. Верх = y, низ = стеля кімнати нижче.</summary>
    private void Floor(FloorId f, float y, Tex top, Rect4 region, Rect4[]? holes = null, Tex bottom = Tex.Plaster,
                       float thick = SLAB, bool creaky = false, bool breakable = false, string tag = "")
    {
        var list = new List<Rect4> { region };
        if (holes != null)
            foreach (var h in holes) list = list.SelectMany(q => Subtract(q, h)).ToList();
        foreach (var q in list)
        {
            Patches.Add(new FloorPatch { Rect = q, Y = y, Floor = f, Creaky = creaky, Breakable = breakable, Tag = tag });
            Box(f, q.X0, y - thick, q.Z0, q.X1, y, q.Z1, top, top, bottom, 1.2f, false, "floor");
        }
    }

    private void Room(string name, FloorId f, Rect4 r) =>
        Rooms.Add(new RoomInfo { Name = name, Floor = f, Rect = r, Y = FloorY(f) });

    private StairRun Stair(string id, FloorId lower, Vector3 bottom, Vector3 top, float width, bool solid, int steps)
    {
        var s = new StairRun(id, lower, bottom, top, width, solid, steps);
        Stairs.Add(s);
        var perp = new Vector2(-s.Dir.Y, s.Dir.X);
        float hw = width * 0.5f;
        for (int i = 0; i < steps; i++)
        {
            float t0 = (float)i / steps, t1 = (float)(i + 1) / steps;
            var p0 = new Vector2(bottom.X, bottom.Z) + s.Dir * (t0 * s.Length);
            var p1 = new Vector2(bottom.X, bottom.Z) + s.Dir * (t1 * s.Length);
            float yTop = bottom.Y + (top.Y - bottom.Y) * t1;
            float yBot = solid ? Math.Min(bottom.Y, top.Y) : yTop - 0.22f;
            float x0 = Math.Min(p0.X, p1.X) - MathF.Abs(perp.X) * hw, x1 = Math.Max(p0.X, p1.X) + MathF.Abs(perp.X) * hw;
            float z0 = Math.Min(p0.Y, p1.Y) - MathF.Abs(perp.Y) * hw, z1 = Math.Max(p0.Y, p1.Y) + MathF.Abs(perp.Y) * hw;
            Box(lower, x0, yBot, z0, x1, yTop, z1, Tex.Planks, Tex.PlanksDark, Tex.PlanksDark, 0.6f, false, "stair");
        }
        return s;
    }

    /// <summary>Перила навколо провалу (колізія висотою 1 м).</summary>
    private void Rail(FloorId f, float y, float x0, float z0, float x1, float z1)
    {
        float t = 0.04f;
        Box(f, Math.Min(x0, x1) - t, y, Math.Min(z0, z1) - t, Math.Max(x0, x1) + t, y + 1.0f, Math.Max(z0, z1) + t,
            Tex.PlanksDark, Tex.PlanksDark, Tex.PlanksDark, 0.4f, true, "rail");
    }

    // ---- Ground ---------------------------------------------------------
    private void BuildGround()
    {
        const FloorId F = FloorId.Ground;
        float y = Y_GROUND;
        // підлоги
        Floor(F, y, Tex.Planks, new Rect4(8, 0, 12, 16), tag: "hall");
        Floor(F, y, Tex.Planks, new Rect4(0, 0, 8, 10), tag: "living");
        Floor(F, y, Tex.PlanksDark, new Rect4(0, 10, 8, 16), new[] { new Rect4(1.6f, 14.3f, 6.1f, 15.7f) }, tag: "sideroom");
        Floor(F, y, Tex.PlanksDark, new Rect4(12, 0, 20, 8), tag: "dining");
        Floor(F, y, Tex.Tile, new Rect4(12, 8, 20, 16), tag: "kitchen");
        // зовнішні стіни
        var front = MakeDoor("Front", F, y, true, 0f, 9.2f, 10.8f, true, LockKind.Key, "MasterKey");
        Wall(F, y, true, 0f, 0, 20, Tex.WallpaperGreen, H, front);
        var back = MakeDoor("BackDoor", F, y, true, 16f, 15.0f, 16.2f, true);
        Wall(F, y, true, 16f, 0, 20, Tex.WallpaperGreen, H, back);
        Wall(F, y, false, 0f, 0, 16, Tex.Wallpaper);
        Wall(F, y, false, 20f, 0, 16, Tex.Wallpaper);
        // внутрішні
        Wall(F, y, false, 8f, 0, 16, Tex.Wallpaper, H, Pass(2.0f, 3.6f));          // хол -> вітальня
        Wall(F, y, false, 12f, 0, 16, Tex.Wallpaper, H, Pass(2.0f, 3.6f));         // хол -> їдальня
        var sideDoor = MakeDoor("SideRoomDoor", F, y, true, 10f, 3.0f, 4.2f, true);
        Wall(F, y, true, 10f, 0, 8, Tex.Wallpaper, H, sideDoor);                   // вітальня -> бічна кімната
        Wall(F, y, true, 8f, 12, 20, Tex.WallpaperKids, H, Pass(15.5f, 17.1f));     // їдальня -> кухня
        // сходи
        Stair("MainStairs", F, new Vector3(10f, y, 4.0f), new Vector3(10f, Y_SECOND, 8.5f), 2.2f, true, 16);
        Stair("BasementStairs", FloorId.Basement, new Vector3(6.1f, Y_BASE, 15.0f), new Vector3(1.6f, y, 15.0f), 1.4f, false, 16);
        Rail(F, y, 2.4f, 14.3f, 6.1f, 14.3f);
        Rail(F, y, 6.1f, 14.3f, 6.1f, 15.7f);
        // кімнати
        Room("Hall", F, new Rect4(8, 0, 12, 16));
        Room("LivingRoom", F, new Rect4(0, 0, 8, 10));
        Room("SideRoom", F, new Rect4(0, 10, 8, 16));
        Room("DiningRoom", F, new Rect4(12, 0, 20, 8));
        Room("Kitchen", F, new Rect4(12, 8, 20, 16));
    }

    // ---- Second ---------------------------------------------------------
    private void BuildSecond()
    {
        const FloorId F = FloorId.Second;
        float y = Y_SECOND;
        var hole = new[] { new Rect4(8.9f, 4.0f, 11.1f, 8.5f) };
        Floor(F, y, Tex.Planks, new Rect4(0, 0, 8, 8), tag: "bedroom1");
        Floor(F, y, Tex.Planks, new Rect4(0, 8, 8, 16), tag: "spareW");
        Floor(F, y, Tex.PlanksDark, new Rect4(8, 0, 12, 12), hole, tag: "corridor");
        Floor(F, y, Tex.Planks, new Rect4(8, 12, 12, 16), tag: "nursery");
        Floor(F, y, Tex.Tile, new Rect4(12, 0, 20, 8), tag: "bathroom");
        Floor(F, y, Tex.PlanksDark, new Rect4(12, 8, 20, 12), tag: "spareE");
        Floor(F, y, Tex.Concrete, new Rect4(12, 12, 20, 16), tag: "secret");
        // зовнішні стіни
        Wall(F, y, true, 0f, 0, 20, Tex.WallpaperGreen);
        Wall(F, y, true, 16f, 0, 20, Tex.WallpaperGreen);
        Wall(F, y, false, 0f, 0, 16, Tex.Wallpaper);
        Wall(F, y, false, 20f, 0, 16, Tex.Wallpaper);
        // стіна коридору (захід): двері спальні та запасної W
        var bedDoor = MakeDoor("BedroomDoor", F, y, false, 8f, 1.2f, 2.4f, true);
        var spW = MakeDoor("SpareWDoor", F, y, false, 8f, 10.2f, 11.4f, true);
        Wall(F, y, false, 8f, 0, 16, Tex.Wallpaper, H, bedDoor, spW);
        // стіна коридору (схід): ванна, запасна E, ТАЄМНИЙ прохід за шафою дитячої
        var bath = MakeDoor("BathDoor", F, y, false, 12f, 1.2f, 2.4f, false);
        var spE = MakeDoor("SpareEDoor", F, y, false, 12f, 9.4f, 10.6f, false, LockKind.Key, "MasterKey");
        var secret = MakeDoor("SecretDoor", F, y, false, 12f, 13.2f, 14.4f, true, LockKind.None, null, true);
        Wall(F, y, false, 12f, 0, 16, Tex.WallpaperKids, H, bath, spE, secret);
        // поперечні
        Wall(F, y, true, 8f, 0, 8, Tex.Wallpaper);                                   // спальня 1 / запасна W
        Wall(F, y, true, 8f, 12, 20, Tex.WallpaperGreen);                            // ванна / запасна E
        Wall(F, y, true, 12f, 12, 20, Tex.WallpaperGreen);                           // запасна E / таємна
        var nurDoor = MakeDoor("NurseryDoor", F, y, true, 12f, 9.2f, 10.8f, true);
        Wall(F, y, true, 12f, 8, 12, Tex.WallpaperKids, H, nurDoor);                 // коридор -> дитяча
        // перила стеклянного провалу сходів
        Rail(F, y, 8.9f, 4.0f, 8.9f, 8.5f);
        Rail(F, y, 11.1f, 4.0f, 11.1f, 8.5f);
        Rail(F, y, 8.9f, 4.0f, 11.1f, 4.0f);
        // сходи на горище (з таємної кімнати)
        Stair("AtticStairs", FloorId.Second, new Vector3(14.2f, y, 14.5f), new Vector3(18.7f, Y_ATTIC, 14.5f), 1.4f, false, 16);
        Room("Bedroom1", F, new Rect4(0, 0, 8, 8));
        Room("SpareRoomW", F, new Rect4(0, 8, 8, 16));
        Room("Corridor2F", F, new Rect4(8, 0, 12, 12));
        Room("Nursery", F, new Rect4(8, 12, 12, 16));
        Room("Bathroom", F, new Rect4(12, 0, 20, 8));
        Room("SpareRoomE", F, new Rect4(12, 8, 20, 12));
        Room("SecretRoom", F, new Rect4(12, 12, 20, 16));
    }

    // ---- Attic ----------------------------------------------------------
    private void BuildAttic()
    {
        const FloorId F = FloorId.Attic;
        float y = Y_ATTIC;
        const float AH = 3.4f;
        var stairHole = new Rect4(14.2f, 13.8f, 18.7f, 15.2f);
        // суцільна підлога з колізією по всій площі горища; єдиний отвір - вихід сходів
        Floor(F, y, Tex.PlanksDark, new Rect4(0, 0, 20, 16), new[] { stairHole }, Tex.Plaster, tag: "attic");
        // стіни
        Wall(F, y, true, 0f, 0, 20, Tex.Beam, AH);
        Wall(F, y, true, 16f, 0, 20, Tex.Beam, AH);
        Wall(F, y, false, 0f, 0, 16, Tex.Beam, AH);
        Wall(F, y, false, 20f, 0, 16, Tex.Beam, AH);
        Wall(F, y, true, 9f, 0, 6, Tex.Beam, AH, Pass(2.4f, 3.6f));                 // кімната гільйотини
        Wall(F, y, false, 6f, 9, 16, Tex.Beam, AH, Pass(12.4f, 13.6f));
        // дах і балки
        Box(F, -0.2f, y + AH, -0.2f, 20.2f, y + AH + 0.2f, 16.2f, Tex.Beam, Tex.Beam, Tex.Beam, 1.5f, false, "roof");
        for (int i = 1; i < 6; i++)
            Box(F, 0, y + AH - 0.25f, i * 20f / 6f - 0.1f, 20, y + AH, i * 20f / 6f + 0.1f, Tex.Beam, Tex.Beam, Tex.Beam, 1f, false, "beam");
        // містки (дошки: відсутні / скриплять / гнилі)
        // (містки більше не потрібні: провалів немає, підлога суцільна)
        // перила люка
        Rail(F, y, 14.2f, 13.8f, 18.7f, 13.8f);
        Rail(F, y, 14.2f, 15.2f, 18.7f, 15.2f);
        Rail(F, y, 14.2f, 13.8f, 14.2f, 15.2f);
        Room("AtticLanding", F, new Rect4(14, 9, 20, 16));
        Room("GuillotineRoom", F, new Rect4(0, 9, 6, 16));
        Room("AtticMain", F, new Rect4(0, 0, 14, 9));
        Room("RavenCage", F, new Rect4(14, 0, 20, 3));
    }

    /// <summary>Місток між двома точками. s0 -> s1: від початку до кінця; дошки по count штук.</summary>
    private void Bridge(FloorId f, float y, bool alongX, float c0, float c1, float s0, float s1, int count,
                        int[] missing, int[] creaky, int[] rotten)
    {
        float len = (s1 - s0) / count;
        for (int i = 0; i < count; i++)
        {
            if (missing.Contains(i)) continue;
            float a = s0 + i * len, b = s0 + (i + 1) * len;
            float lo = Math.Min(a, b), hi = Math.Max(a, b) - 0.04f;
            var r = alongX ? new Rect4(lo, c0, hi, c1) : new Rect4(c0, lo, c1, hi);
            Floor(f, y, Tex.PlanksDark, r, null, Tex.PlanksDark, 0.08f, creaky.Contains(i), rotten.Contains(i),
                  rotten.Contains(i) ? "rotten" : creaky.Contains(i) ? "creaky" : "plank");
        }
        // каната-поручні (без колізії)
        float mn = Math.Min(s0, s1), mx = Math.Max(s0, s1);
        foreach (float c in new[] { c0, c1 })
        {
            if (alongX) Box(f, mn, y + 0.9f, c - 0.02f, mx, y + 0.94f, c + 0.02f, Tex.Beam, Tex.Beam, Tex.Beam, 0.3f, false, "rope");
            else Box(f, c - 0.02f, y + 0.9f, mn, c + 0.02f, y + 0.94f, mx, Tex.Beam, Tex.Beam, Tex.Beam, 0.3f, false, "rope");
        }
    }

    // ---- Basement + SubBasement + Garage + тунель ------------------------
    private void BuildBasement()
    {
        const FloorId F = FloorId.Basement;
        float y = Y_BASE;
        var subHole = new Rect4(1.0f, 3.0f, 3.0f, 6.64f);
        Floor(F, y, Tex.Concrete, new Rect4(0, 0, 12, 16), new[] { subHole }, Tex.Concrete, tag: "basement");
        Floor(F, y, Tex.Concrete, new Rect4(12, 0, 20, 16), tag: "garage");
        // зовнішні стіни (висота до плити першого поверху)
        Wall(F, y, true, 0f, 0, 20, Tex.Concrete);
        Wall(F, y, true, 16f, 0, 20, Tex.Concrete, H, Pass(9.0f, 10.0f, 1.3f));      // лаз-труба з двору
        Wall(F, y, false, 0f, 0, 16, Tex.Concrete);
        Wall(F, y, false, 20f, 0, 16, Tex.Concrete);
        var garage = MakeDoor("GarageDoor", F, y, false, 12f, 7.0f, 8.6f, true, LockKind.Key, "MasterKey");
        Wall(F, y, false, 12f, 0, 16, Tex.Concrete, H, garage);
        // парова сауна в гаражі
        var sauna = MakeDoor("SaunaDoor", F, y, false, 16.8f, 13.4f, 14.4f, true);
        Wall(F, y, false, 16.8f, 12.2f, 15.8f, Tex.Plaster, H, sauna);
        Wall(F, y, true, 12.2f, 16.8f, 20, Tex.Plaster);
        Wall(F, y, true, 15.8f, 16.8f, 20, Tex.Plaster);
        // колони
        foreach (var (px, pz) in new[] { (4f, 5f), (8f, 5f), (4f, 11f), (8f, 11f), (15f, 9f), (15f, 13f) })
            Box(F, px - 0.25f, y, pz - 0.25f, px + 0.25f, y + H, pz + 0.25f, Tex.Concrete, Tex.Concrete, Tex.Concrete, 1f, true, "pillar");
        // таємна кімната (SubBasement): сходи вниз
        const FloorId S = FloorId.SubBasement;
        float ys = Y_SUB;
        Floor(S, ys, Tex.Concrete, new Rect4(0, 0, 6, 6.8f), null, Tex.Concrete, tag: "secretbasement");
        float sh = 2.4f;
        Wall(S, ys, true, 0f, 0, 6, Tex.Stone, sh);
        Wall(S, ys, true, 6.8f, 0, 6, Tex.Stone, sh);
        Wall(S, ys, false, 0f, 0, 6.8f, Tex.Stone, sh);
        Wall(S, ys, false, 6f, 0, 6.8f, Tex.Stone, sh);
        Stair("SecretStairs", S, new Vector3(2.0f, ys, 3.0f), new Vector3(2.0f, y, 6.64f), 2.0f, false, 13);
        Rail(F, y, 1.0f, 3.0f, 1.0f, 6.64f);
        Rail(F, y, 3.0f, 3.0f, 3.0f, 6.64f);
        Rail(F, y, 1.0f, 3.0f, 3.0f, 3.0f);
        // тунель-труба з двору (Y підлоги = -3.2): низька, тільки навприсядки
        Floor(F, y, Tex.Concrete, new Rect4(9, 16, 10, 19.5f), null, Tex.Concrete, tag: "tunnel");
        float th = 1.3f;
        Box(F, 8.9f, y, 16f, 9.0f, y + th, 18.5f, Tex.Metal, Tex.Metal, Tex.Metal, 0.8f, true, "pipe");
        Box(F, 10.0f, y, 16f, 10.1f, y + th, 18.5f, Tex.Metal, Tex.Metal, Tex.Metal, 0.8f, true, "pipe");
        Box(F, 8.9f, y + th, 16f, 10.1f, y + th + 0.15f, 18.5f, Tex.Metal, Tex.Metal, Tex.Metal, 0.8f, true, "pipe");
        Wall(F, y, true, 18.5f, 9, 10, Tex.Metal, Y_GROUND - y, Pass(9.0f, 10.0f, th));   // ствол люка
        Wall(F, y, true, 19.5f, 9, 10, Tex.Metal, Y_GROUND - y);
        Wall(F, y, false, 9f, 18.5f, 19.5f, Tex.Metal, Y_GROUND - y);
        Wall(F, y, false, 10f, 18.5f, 19.5f, Tex.Metal, Y_GROUND - y);
        Ladders.Add(new LadderDef { Id = "HatchLadder", Pos = new Vector3(9.5f, y, 19.2f), YBottom = y, YTop = Y_GROUND, Facing = new Vector2(0, -1) });
        Room("Basement", F, new Rect4(0, 0, 12, 16));
        Room("Garage", F, new Rect4(12, 0, 20, 16));
        Room("Sauna", F, new Rect4(16.8f, 12.2f, 20, 15.8f));
        Room("SecretBasement", S, new Rect4(0, 0, 6, 6.8f));
        Room("Tunnel", F, new Rect4(9, 16, 10, 19.5f));
    }

    // ---- Outdoor --------------------------------------------------------
    private void BuildOutdoor()
    {
        const FloorId F = FloorId.Outdoor;
        float y = Y_GROUND;
        var hatch = new Rect4(9.0f, 18.5f, 10.0f, 19.5f);
        Floor(F, y, Tex.Dirt, new Rect4(-5, 16.1f, 25, 36), new[] { hatch }, Tex.Dirt, tag: "backyard");
        Floor(F, y, Tex.Dirt, new Rect4(-5, -8, 25, -0.1f), null, Tex.Dirt, tag: "frontyard");
        // паркан
        void Fence(float x0, float z0, float x1, float z1) =>
            Box(F, x0, y, z0, x1, y + 2.5f, z1, Tex.Stone, Tex.Stone, Tex.Stone, 1.2f, true, "fence");
        Fence(-5.3f, 16.1f, -5f, 36f); Fence(25f, 16.1f, 25.3f, 36f); Fence(-5f, 36f, 25f, 36.3f);
        Fence(-5.3f, -8f, -5f, -0.1f); Fence(25f, -8f, 25.3f, -0.1f); Fence(-5f, -8.3f, 25f, -8f);
        // сарай із колодкою (Shed)
        var shedDoor = MakeDoor("ShedDoor", F, y, true, 27f, 20.4f, 21.6f, true, LockKind.Padlock, "ShedKey");
        Wall(F, y, true, 27f, 19, 23, Tex.Planks, 2.6f, shedDoor);
        Wall(F, y, true, 32f, 19, 23, Tex.Planks, 2.6f);
        Wall(F, y, false, 19f, 27, 32, Tex.Planks, 2.6f);
        Wall(F, y, false, 23f, 27, 32, Tex.Planks, 2.6f);
        Box(F, 18.8f, y + 2.6f, 26.8f, 23.2f, y + 2.8f, 32.2f, Tex.Beam, Tex.Beam, Tex.Beam, 1.2f, false, "shedroof");
        Floor(F, y + 0.02f, Tex.PlanksDark, new Rect4(19.1f, 27.1f, 22.9f, 31.9f), null, Tex.PlanksDark, 0.02f, tag: "shedfloor");
        // кам'яна огорожа колодязя — частина Furniture "Well"
        Room("Backyard", F, new Rect4(-5, 16.1f, 25, 36));
        Room("Shed", F, new Rect4(19, 27, 23, 32));
        Room("FrontYard", F, new Rect4(-5, -8, 25, 0));
        ExitZone = new BoundingBox(new Vector3(8.8f, 0f, -3.0f), new Vector3(11.2f, 2.5f, -0.6f));
    }

    // ---- Меблі ----------------------------------------------------------
    private Furniture Add(string id, FurnitureType t, FloorId f, float x, float z, float w, float h, float d,
                          float rotY = 0f, bool hide = false, float elev = 0f, string? model = null,
                          Tex tex = Tex.PlanksDark, bool collides = true)
    {
        var fu = new Furniture
        {
            Id = id, Type = t, Floor = f, Pos = new Vector3(x, FloorY(f) + 0f, z), RotY = rotY,
            Size = new Vector3(w, h, d), Hideable = hide, Elev = elev, ModelFile = model, Texture = tex, Collides = collides
        };
        if (f == FloorId.Outdoor) fu.Pos = new Vector3(x, Y_GROUND, z);
        fu.RecomputeBounds();
        Furnitures.Add(fu);
        return fu;
    }

    private void BuildFurniture()
    {
        const FloorId S2 = FloorId.Second, G = FloorId.Ground, B = FloorId.Basement, A = FloorId.Attic, O = FloorId.Outdoor;
        // --- 2-й поверх ---
        Add("bed_start", FurnitureType.Bed, S2, 0.75f, 1.3f, 1.1f, 0.8f, 2.0f, 0f, true, 0f, "bed.glb");
        Add("nightstand_start", FurnitureType.Nightstand, S2, 1.75f, 0.55f, 0.5f, 0.6f, 0.45f, 0f, false, 0f, "prop_nightstand.glb", Tex.Planks);
        Add("wardrobe_bedroom1", FurnitureType.Wardrobe, S2, 0.4f, 5.5f, 1.2f, 2.0f, 0.55f, 90f, true, 0f, "wardrobe_body.glb");
        Add("sink_bath", FurnitureType.Sink, S2, 19.5f, 3.0f, 0.6f, 0.9f, 0.5f, -90f, false, 0f, "prop_sink.glb", Tex.Tile);
        Add("shelf_bath", FurnitureType.Shelf, S2, 19.75f, 6.0f, 0.3f, 1.4f, 1.0f, 0f, false, 0f, "prop_shelf_bath.glb", Tex.Planks);   // довга сторона (1 м) вздовж стіни X=20, не крізь неї
        Add("bathtub", FurnitureType.Bathtub, S2, 16.2f, 0.55f, 0.8f, 0.6f, 1.9f, 90f, false, 0f, "prop_bathtub.glb", Tex.Tile);
        Add("crib", FurnitureType.Crib, S2, 9.0f, 15.2f, 0.7f, 0.9f, 1.3f, 0f, false, 0f, "prop_crib.glb", Tex.Planks);
        Add("wardrobe_secret", FurnitureType.WardrobeSecret, S2, 11.62f, 13.8f, 1.2f, 2.0f, 0.55f, -90f, true, 0f, "wardrobe_body.glb");
        Add("bed_spareW", FurnitureType.Bed, S2, 0.75f, 13.0f, 1.1f, 0.8f, 2.0f, 0f, true, 0f, "bed.glb");
        Add("chest_spareW", FurnitureType.Chest, S2, 5.0f, 15.3f, 0.9f, 0.5f, 0.5f, 180f, false, 0f, "chest_body.glb");
        Add("wardrobe_spareE", FurnitureType.Wardrobe, S2, 19.6f, 10.0f, 1.2f, 2.0f, 0.55f, -90f, true, 0f, "wardrobe_body.glb");
        // --- 1-й поверх ---
        Add("fireplace", FurnitureType.Fireplace, G, 0.4f, 5.0f, 1.6f, 1.4f, 0.6f, 90f, false, 0f, "prop_fireplace.glb", Tex.Stone);
        Add("piano", FurnitureType.Piano, G, 3.5f, 0.55f, 1.5f, 1.2f, 0.6f, 0f, false, 0f, "prop_piano.glb", Tex.PlanksDark);
        Add("sofa", FurnitureType.Sofa, G, 4.5f, 8.0f, 2.0f, 0.8f, 0.9f, 180f, false, 0f, "prop_sofa.glb", Tex.PlanksDark);
        Add("shelf_side", FurnitureType.Shelf, G, 7.6f, 13.0f, 0.4f, 1.8f, 2.0f, -90f, false, 0f, "prop_shelf_side.glb", Tex.Planks);
        Add("dining_table", FurnitureType.Table, G, 16.0f, 3.5f, 1.1f, 0.8f, 2.8f, 0f, false, 0f, "prop_table.glb", Tex.Planks);
        Add("kitchen_counter", FurnitureType.Counter, G, 19.6f, 11.5f, 3.0f, 0.9f, 0.6f, -90f, false, 0f, "prop_counter.glb", Tex.Planks);
        Add("microwave", FurnitureType.Microwave, G, 19.6f, 10.4f, 0.45f, 0.3f, 0.35f, -90f, false, 0.9f, "prop_microwave.glb", Tex.Metal);
        Add("fridge", FurnitureType.Fridge, G, 12.55f, 15.4f, 0.7f, 1.8f, 0.7f, 0f, false, 0f, "prop_fridge.glb", Tex.Metal);
        Add("grandfather_clock", FurnitureType.Clock, G, 8.4f, 14.0f, 0.4f, 1.9f, 0.3f, 90f, false, 0f, "prop_clock.glb", Tex.PlanksDark);
        // --- підвал, гараж, таємна кімната ---
        Add("safe", FurnitureType.Safe, B, 11.3f, 0.5f, 0.6f, 0.7f, 0.5f, 0f, false, 0f, "safe_body.glb", Tex.Metal);
        Add("furnace", FurnitureType.Furnace, B, 1.2f, 12.0f, 1.2f, 1.8f, 1.2f, 0f, false, 0f, "prop_furnace.glb", Tex.Metal);
        Add("car", FurnitureType.Car, B, 15.4f, 4.6f, 1.9f, 1.4f, 4.2f, 0f, false, 0f, "prop_car.glb", Tex.Metal);
        Add("workbench", FurnitureType.Workbench, B, 19.55f, 8.0f, 2.4f, 0.9f, 0.7f, -90f, false, 0f, "prop_workbench.glb", Tex.Planks);
        Add("sauna_bench", FurnitureType.SaunaBench, B, 18.6f, 14.9f, 1.6f, 0.5f, 0.6f, 0f, false, 0f, "prop_sauna_bench.glb", Tex.Planks);
        Add("crossbow_table", FurnitureType.CrossbowTable, FloorId.SubBasement, 4.8f, 1.2f, 1.2f, 0.8f, 0.7f, 0f, false, 0f, "prop_crossbow_table.glb", Tex.Planks);
        // --- горище ---
        Add("guillotine", FurnitureType.Guillotine, A, 2.5f, 13.0f, 1.0f, 2.4f, 1.3f, 90f, false, 0f, "prop_guillotine.glb", Tex.Planks);
        Add("raven_cage", FurnitureType.RavenCage, A, 18.6f, 1.4f, 0.9f, 1.6f, 0.9f, 0f, false, 0f, "prop_raven_cage.glb", Tex.Metal);
        foreach (var (cx, cz) in new[] { (4f, 2f), (9f, 6f), (12f, 3f), (2f, 7f) })
            Add($"crate_{cx}_{cz}", FurnitureType.Crate, A, cx, cz, 1.0f, 1.0f, 1.0f, 0f, false, 0f, "prop_crate.glb", Tex.Planks);
        // --- двір ---
        Add("well", FurnitureType.Well, O, 3.5f, 24.0f, 1.8f, 1.1f, 1.8f, 0f, false, 0f, "prop_well.glb", Tex.Stone);
        Add("hatch", FurnitureType.Hatch, O, 9.5f, 19.0f, 1.0f, 0.05f, 1.0f, 0f, false, 0f, "prop_hatch.glb", Tex.Metal, false);
    }

    /// <summary>Таємний прохід: шафа в дитячій відсувається, двері відкриваються.</summary>
    public void RevealSecretPassage()
    {
        var w = Furnitures.First(f => f.Type == FurnitureType.WardrobeSecret);
        w.Pos += new Vector3(0f, 0f, 1.3f);
        w.RecomputeBounds();
        var d = Doors.First(x => x.Id == "SecretDoor");
        d.Hidden = false;
        d.Lock = LockKind.None;
    }

    // ---- Випадкова розстановка предметів (кожна нова гра - інакше) -----------------
    private sealed class Spot
    {
        public string Where; public FloorId Floor; public float X, Y, Z;
        public bool Garage;      // гараж зачинений майстер-ключем: ключ тут лежати не може
        public bool Noisy;       // клітка з круком
        public Spot(string where, FloorId f, float x, float y, float z, bool garage = false, bool noisy = false)
        { Where = where; Floor = f; X = x; Y = y; Z = z; Garage = garage; Noisy = noisy; }
    }

    private void BuildItemSpawns()
    {
        var rng = new Random();
        const FloorId S2 = FloorId.Second, G = FloorId.Ground, B = FloorId.Basement, A = FloorId.Attic;
        var spots = new List<Spot>
        {
            new("bath shelf", S2, 19.75f, Y_SECOND + 1.02f, 6.0f),
            new("crib", S2, 9.0f, Y_SECOND + 0.47f, 15.2f),
            new("dining table", G, 16.0f, 0.82f, 2.6f),
            new("dining table", G, 16.0f, 0.82f, 4.3f),
            new("kitchen counter", G, 19.6f, 0.92f, 12.5f),
            new("kitchen counter", G, 19.6f, 0.92f, 11.5f),
            new("sofa", G, 4.5f, 0.56f, 8.0f),
            new("bookshelf", G, 7.6f, 0.93f, 13.0f),
            new("fireplace mantel", G, 0.4f, 1.42f, 5.0f),
            new("sauna bench", B, 18.6f, Y_BASE + 0.52f, 14.9f),
            new("workbench", B, 19.55f, Y_BASE + 0.92f, 7.5f, garage: true),
            new("raven cage", A, 18.6f, Y_ATTIC + 0.57f, 1.4f, noisy: true),
            new("crate", A, 4f, Y_ATTIC + 1.02f, 2f),
            new("crate", A, 9f, Y_ATTIC + 1.02f, 6f),
            new("crate", A, 12f, Y_ATTIC + 1.02f, 3f),
            new("crate", A, 2f, Y_ATTIC + 1.02f, 7f),
        };
        // перемішуємо місця
        for (int i = spots.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (spots[i], spots[j]) = (spots[j], spots[i]);
        }

        void Put(string item, Spot s)
        {
            spots.Remove(s);
            ItemSpawns.Add(new ItemSpawn
            {
                Item = item, Where = s.Where, Floor = s.Floor, Pos = new Vector3(s.X, s.Y, s.Z), Noisy = s.Noisy
            });
        }

        // майстер-ключ відкриває гараж, тож він ніколи не лежить у гаражі
        Put("MasterKey", spots.First(s => !s.Garage));
        foreach (var item in new[] { "Hammer", "CuttingPliers", "Melon", "Screwdriver", "Cogwheels", "Teddy" })
            Put(item, spots[0]);

        // ці два предмети завжди на своїх місцях: капкан у сараї (ключ - у колодязі), арбалет у таємній кімнаті
        ItemSpawns.Add(new ItemSpawn { Item = "BearTrap", Where = "shed", Floor = FloorId.Outdoor, Pos = new Vector3(21.0f, 0.1f, 30.5f) });
        ItemSpawns.Add(new ItemSpawn { Item = "Crossbow", Where = "secret room table", Floor = FloorId.SubBasement, Pos = new Vector3(4.8f, Y_SUB + 0.85f, 1.2f) });
    }

    // ---- Waypoints ------------------------------------------------------
    private int Wp(string id, FloorId f, float x, float z, float dy = 0f)
    {
        var w = new Waypoint { Index = Waypoints.Count, Id = id, Floor = f, Pos = new Vector3(x, FloorY(f) + dy, z) };
        if (f == FloorId.Outdoor) w.Pos = new Vector3(x, Y_GROUND, z);
        Waypoints.Add(w);
        _wpIndex[id] = w.Index;
        return w.Index;
    }

    private void Link(string a, string b)
    {
        int ia = _wpIndex[a], ib = _wpIndex[b];
        if (!Waypoints[ia].Links.Contains(ib)) Waypoints[ia].Links.Add(ib);
        if (!Waypoints[ib].Links.Contains(ia)) Waypoints[ib].Links.Add(ia);
    }

    private void Chain(params string[] ids)
    {
        for (int i = 0; i + 1 < ids.Length; i++) Link(ids[i], ids[i + 1]);
    }

    private void BuildWaypoints()
    {
        const FloorId G = FloorId.Ground, S2 = FloorId.Second, A = FloorId.Attic, B = FloorId.Basement, S = FloorId.SubBasement, O = FloorId.Outdoor;
        // Ground
        Wp("G_Front", G, 10, 1.5f); Wp("G_HallS", G, 10, 3.0f); Wp("G_HallW", G, 8.45f, 6.2f); Wp("G_HallE", G, 11.55f, 6.2f);
        Wp("G_HallN", G, 10, 10.5f); Wp("G_HallFar", G, 10, 14.5f);
        Wp("G_Liv1", G, 5, 2.8f); Wp("G_Liv2", G, 3.5f, 6.0f); Wp("G_LivDoor", G, 3.6f, 9.0f);
        Wp("G_Side1", G, 3.6f, 12.0f); Wp("G_BsmTop", G, 1.0f, 15.0f);
        Wp("G_Din1", G, 14.5f, 2.8f); Wp("G_Din2", G, 17, 5.5f); Wp("G_KitDoor", G, 16.3f, 8.0f);
        Wp("G_Kit1", G, 17, 12); Wp("G_BackDoor", G, 15.6f, 15.0f);
        Chain("G_Front", "G_HallS", "G_HallW", "G_HallN", "G_HallE", "G_HallS");
        Chain("G_HallN", "G_HallFar");
        Chain("G_HallS", "G_Liv1", "G_Liv2", "G_LivDoor", "G_Side1", "G_BsmTop");
        Chain("G_HallS", "G_Din1", "G_Din2", "G_KitDoor", "G_Kit1", "G_BackDoor");
        // Second
        Wp("S_Bed1", S2, 3.5f, 3.5f); Wp("S_Bed1Door", S2, 7.2f, 1.8f); Wp("S_Cor1", S2, 10, 1.8f);
        Wp("S_CorW", S2, 8.45f, 6.2f); Wp("S_CorNW", S2, 8.45f, 9.6f); Wp("S_Land", S2, 10, 10.2f);
        Wp("S_CorE", S2, 11.55f, 6.2f); Wp("S_CorNE", S2, 11.55f, 9.6f); Wp("S_CorEnd", S2, 10, 11.6f);
        Wp("S_Bath", S2, 16, 4); Wp("S_BathDoor", S2, 13.0f, 1.8f);
        Wp("S_SpW", S2, 4, 12); Wp("S_SpWDoor", S2, 7.2f, 10.8f);
        Wp("S_SpE", S2, 16, 10); Wp("S_SpEDoor", S2, 12.8f, 10.0f);
        Wp("S_Nur", S2, 10, 14); Wp("S_NurDoor", S2, 10, 12.6f);
        Wp("S_Secret", S2, 15.5f, 14.5f); Wp("S_SecretDoor", S2, 12.8f, 13.8f); Wp("S_AtticBot", S2, 14.4f, 14.5f);
        Chain("S_Bed1", "S_Bed1Door", "S_Cor1", "S_BathDoor", "S_Bath");
        Chain("S_Cor1", "S_CorW", "S_CorNW", "S_Land"); Chain("S_Cor1", "S_CorE", "S_CorNE", "S_Land");
        Chain("S_Land", "S_CorEnd", "S_NurDoor", "S_Nur");
        Chain("S_CorNW", "S_SpWDoor", "S_SpW"); Chain("S_CorNE", "S_SpEDoor", "S_SpE");
        Chain("S_Nur", "S_SecretDoor", "S_Secret", "S_AtticBot");
        // Attic
        Wp("A_Top", A, 19.4f, 14.5f); Wp("A_Land", A, 17, 11); Wp("A_B1E", A, 14.5f, 13); Wp("A_B1M", A, 10, 13);
        Wp("A_B1W", A, 6.5f, 13); Wp("A_Guil", A, 3, 12.5f); Wp("A_B2N", A, 17, 9.5f); Wp("A_B2S", A, 17, 2.5f);
        Wp("A_Raven", A, 17.5f, 1.8f); Wp("A_Main1", A, 11, 2); Wp("A_Main2", A, 8, 5.5f); Wp("A_Main3", A, 3, 5);
        Chain("A_Top", "A_Land", "A_B1E", "A_B1M", "A_B1W", "A_Guil");
        Chain("A_Land", "A_B2N", "A_B2S", "A_Raven", "A_Main1", "A_Main2", "A_Main3", "A_Guil");
        // Basement / Garage / SubBasement
        Wp("B_StairBot", B, 6.6f, 15.0f); Wp("B_M1", B, 6, 10); Wp("B_M2", B, 6, 7); Wp("B_Sub", B, 2, 7.8f);
        Wp("B_M3", B, 9.5f, 4); Wp("B_Safe", B, 11.3f, 2.2f); Wp("B_Tunnel", B, 9.5f, 15.0f);
        Wp("B_GarDoor", B, 12, 7.8f); Wp("Ga_1", B, 15, 8); Wp("Ga_2", B, 15, 12); Wp("Ga_3", B, 14.8f, 2);
        Wp("Ga_Sauna", B, 16.4f, 13.9f); Wp("S_Bot", S, 2, 2.4f); Wp("S_Cross", S, 4.8f, 1.8f);
        Chain("B_StairBot", "B_M1", "B_M2", "B_M3", "B_Safe"); Chain("B_M2", "B_Sub"); Chain("B_M1", "B_Tunnel");
        Chain("B_M2", "B_GarDoor", "Ga_1", "Ga_2", "Ga_Sauna"); Chain("Ga_1", "Ga_3");
        Chain("B_Sub", "S_Bot", "S_Cross");
        // Outdoor
        Wp("O_Back", O, 15.6f, 17.5f); Wp("O_Mid", O, 12, 22); Wp("O_Well", O, 6, 22); Wp("O_Hatch", O, 9.5f, 17.8f);
        Wp("O_Shed", O, 21, 26); Wp("O_Far", O, 12, 30);
        Chain("O_Back", "O_Mid", "O_Well"); Chain("O_Back", "O_Hatch"); Chain("O_Mid", "O_Shed"); Chain("O_Mid", "O_Far");
        // міжповерхові переходи
        Link("G_HallS", "S_Land");        // головні сходи (низ хола -> площадка 2-го поверху)
        Link("G_BsmTop", "B_StairBot");   // сходи в підвал
        Link("S_AtticBot", "A_Top");      // сходи на горище
        Link("G_BackDoor", "O_Back");     // кухня -> двір
        Link("O_Hatch", "B_Tunnel");      // люк -> труба -> підвал
        TrapSpots.AddRange(new[] { Waypoints[_wpIndex["G_HallS"]].Pos, Waypoints[_wpIndex["S_Cor1"]].Pos,
            Waypoints[_wpIndex["B_GarDoor"]].Pos, Waypoints[_wpIndex["G_LivDoor"]].Pos, Waypoints[_wpIndex["S_NurDoor"]].Pos });
    }

    private void BuildAnchors()
    {
        Anchors["PlayerStart"] = new Vector3(2.4f, Y_SECOND, 3.0f);
        Anchors["CaretakerStart"] = new Vector3(10f, Y_GROUND, 12f);
        Anchors["FrontDoor"] = new Vector3(10f, Y_GROUND, 0.15f);
        // 5 замків вхідних дверей (на внутрішній стороні дверей): дошки, колодка, кодовий, дроти, щілина
        Anchors["Lock_Boards"] = new Vector3(10.0f, 1.10f, 0.20f);
        Anchors["Lock_Padlock"] = new Vector3(10.45f, 0.55f, 0.20f);
        Anchors["Lock_Code"] = new Vector3(9.55f, 1.40f, 0.20f);
        Anchors["Lock_Wires"] = new Vector3(10.0f, 2.00f, 0.20f);
        Anchors["Lock_Keyhole"] = new Vector3(10.55f, 1.10f, 0.20f);
        Anchors["Piano"] = new Vector3(3.5f, 0.6f, 1.0f);
        Anchors["WellHandle"] = new Vector3(3.5f, 1.1f, 23.2f);
        Anchors["Guillotine"] = new Vector3(3.3f, Y_ATTIC, 13.0f);
        Anchors["Safe"] = new Vector3(11.3f, Y_BASE, 1.1f);
        Anchors["Crossbow"] = new Vector3(4.8f, Y_SUB + 0.85f, 1.2f);
    }

    // ------------------------------------------------------------------
    //  Навігація (A* по waypoints)
    // ------------------------------------------------------------------
    public Waypoint Nearest(Vector3 p, FloorId? floor = null)
    {
        Waypoint best = Waypoints[0];
        float bd = float.MaxValue;
        foreach (var w in Waypoints)
        {
            if (floor.HasValue && w.Floor != floor.Value) continue;
            float d = Vector3.DistanceSquared(w.Pos, p);
            if (d < bd) { bd = d; best = w; }
        }
        return best;
    }

    public List<int> FindPath(int from, int to)
    {
        var open = new PriorityQueue<int, float>();
        var g = new Dictionary<int, float> { [from] = 0f };
        var prev = new Dictionary<int, int>();
        open.Enqueue(from, 0f);
        while (open.TryDequeue(out int cur, out _))
        {
            if (cur == to) break;
            foreach (int nb in Waypoints[cur].Links)
            {
                float step = Vector3.Distance(Waypoints[cur].Pos, Waypoints[nb].Pos);
                float ng = g[cur] + step;
                if (!g.TryGetValue(nb, out float old) || ng < old)
                {
                    g[nb] = ng; prev[nb] = cur;
                    open.Enqueue(nb, ng + Vector3.Distance(Waypoints[nb].Pos, Waypoints[to].Pos));
                }
            }
        }
        var path = new List<int>();
        if (!prev.ContainsKey(to) && from != to) return path;
        for (int c = to; ; c = prev[c]) { path.Add(c); if (c == from) break; }
        path.Reverse();
        return path;
    }

    public string RoomName(Vector3 p)
    {
        var f = FloorOf(p.Y);
        foreach (var r in Rooms)
            if (r.Floor == f && r.Rect.Contains(p.X, p.Z)) return r.Name;
        foreach (var r in Rooms)                         // двір має Floor=Outdoor
            if (r.Floor == FloorId.Outdoor && p.Y > -0.5f && r.Rect.Contains(p.X, p.Z)) return r.Name;
        return "Unknown";
    }

    // ------------------------------------------------------------------
    //  Колізії та висота підлоги
    // ------------------------------------------------------------------
    /// <summary>Висота найвищої опорної поверхні не вище p.Y + stepUp. -∞ → прірва.</summary>
    public float SurfaceY(Vector3 p, float stepUp = 0.6f)
    {
        float limit = p.Y + stepUp, best = float.NegativeInfinity;
        foreach (var pt in Patches)
            if (pt.Y <= limit && pt.Y > best && pt.Contains(p.X, p.Z)) best = pt.Y;
        foreach (var s in Stairs)
            if (s.Contains(p.X, p.Z))
            {
                float h = s.HeightAt(p.X, p.Z);
                if (h <= limit && h > best) best = h;
            }
        return best;
    }

    public FloatPatchInfo? PatchUnder(Vector3 p)
    {
        FloorPatch? best = null;
        foreach (var pt in Patches)
            if (pt.Y <= p.Y + 0.1f && pt.Contains(p.X, p.Z) && (best == null || pt.Y > best.Y)) best = pt;
        return best == null ? null : new FloatPatchInfo(best);
    }

    public bool Blocked(Vector3 p, float radius, float height)
    {
        float y0 = p.Y + 0.35f, y1 = p.Y + height;
        float x0 = p.X - radius, x1 = p.X + radius, z0 = p.Z - radius, z1 = p.Z + radius;
        foreach (var s in Solids)
        {
            if (!s.Collides) continue;
            var b = s.Bounds;
            if (b.Max.Y <= y0 || b.Min.Y >= y1) continue;
            if (b.Max.X > x0 && b.Min.X < x1 && b.Max.Z > z0 && b.Min.Z < z1) return true;
        }
        foreach (var d in Doors)
        {
            if (!d.Blocks) continue;
            var b = d.ClosedBounds;
            if (b.Max.Y <= y0 || b.Min.Y >= y1) continue;
            if (b.Max.X > x0 && b.Min.X < x1 && b.Max.Z > z0 && b.Min.Z < z1) return true;
        }
        foreach (var f in Furnitures)
        {
            if (!f.Collides) continue;
            var b = f.Bounds;
            if (b.Max.Y <= y0 || b.Min.Y >= y1) continue;
            if (b.Max.X > x0 && b.Min.X < x1 && b.Max.Z > z0 && b.Min.Z < z1) return true;
        }
        return false;
    }

    /// <summary>Рух з ковзанням по осях. Вертикаль (Y) вирішує викликач через SurfaceY.</summary>
    public Vector3 MoveAndSlide(Vector3 pos, Vector3 delta, float radius, float height)
    {
        var p = pos;
        var tx = new Vector3(p.X + delta.X, p.Y, p.Z);
        if (!Blocked(tx, radius, height)) p = tx;
        var tz = new Vector3(p.X, p.Y, p.Z + delta.Z);
        if (!Blocked(tz, radius, height)) p = tz;
        return p;
    }

    /// <summary>Чи є пряма видимість між двома точками (для Raycast ворога): перевіряє стіни, двері, меблі.</summary>
    public bool LineOfSight(Vector3 a, Vector3 b)
    {
        int steps = Math.Max(2, (int)(Vector3.Distance(a, b) / 0.2f));
        for (int i = 1; i < steps; i++)
        {
            var p = Vector3.Lerp(a, b, (float)i / steps);
            foreach (var s in Solids)
            {
                if (!s.Collides || s.Tag == "rail") continue;
                var bb = s.Bounds;
                if (p.X > bb.Min.X && p.X < bb.Max.X && p.Y > bb.Min.Y && p.Y < bb.Max.Y && p.Z > bb.Min.Z && p.Z < bb.Max.Z) return false;
            }
            foreach (var d in Doors)
            {
                if (!d.Blocks) continue;
                var bb = d.ClosedBounds;
                if (p.X > bb.Min.X && p.X < bb.Max.X && p.Y > bb.Min.Y && p.Y < bb.Max.Y && p.Z > bb.Min.Z && p.Z < bb.Max.Z) return false;
            }
            foreach (var f in Furnitures)
            {
                if (!f.Collides) continue;
                var bb = f.Bounds;
                if (p.X > bb.Min.X && p.X < bb.Max.X && p.Y > bb.Min.Y && p.Y < bb.Max.Y && p.Z > bb.Min.Z && p.Z < bb.Max.Z) return false;
            }
        }
        return true;
    }

    public DoorDef? NearestDoor(Vector3 p, float maxDist)
    {
        DoorDef? best = null; float bd = maxDist * maxDist;
        foreach (var d in Doors)
        {
            if (d.Hidden) continue;
            float dd = Vector3.DistanceSquared(d.Center, p + new Vector3(0, 1f, 0));
            if (dd < bd) { bd = dd; best = d; }
        }
        return best;
    }

    // ------------------------------------------------------------------
    //  Моделі та малювання
    // ------------------------------------------------------------------
    /// <summary>Завантажує .glb меблів, якщо вони є в assets/ (інакше малюються плейсхолдери-ящики).</summary>
    public void LoadModels(string assetsDir)
    {
        // однакові меблі (ящики, ліжка, шафи) ділять одну модель — менше пам'яті й швидший старт
        var cache = new Dictionary<string, Model>();
        foreach (var f in Furnitures)
        {
            if (f.ModelFile == null) continue;
            if (!cache.TryGetValue(f.ModelFile, out var m))
            {
                string? path = AssetPaths.Resolve(f.ModelFile);      // на Android - ім'я файлу всередині APK (assets/)
                if (path == null)
                {
                    path = Path.Combine(assetsDir, f.ModelFile);
                    if (!File.Exists(path)) { Diag.Log("MISSING: " + f.ModelFile); continue; }
                }
                m = Raylib.LoadModel(path);
                Diag.LogModel(f.ModelFile, path, m);
                cache[f.ModelFile] = m;
            }
            f.Model = m;
        }
    }

    public void UnloadModels()
    {
        var done = new HashSet<string>();
        foreach (var f in Furnitures)
        {
            if (!f.Model.HasValue) continue;
            if (done.Add(f.ModelFile ?? f.Id)) Raylib.UnloadModel(f.Model.Value);
            f.Model = null;
        }
    }

    private static Color FloorTint(FloorId f) => f switch
    {
        FloorId.SubBasement => new Color((byte)140, (byte)140, (byte)150, (byte)255),
        FloorId.Basement => new Color((byte)170, (byte)170, (byte)175, (byte)255),
        FloorId.Attic => new Color((byte)190, (byte)180, (byte)170, (byte)255),
        FloorId.Outdoor => new Color((byte)150, (byte)160, (byte)190, (byte)255),
        _ => Gfx.White
    };

    /// <summary>Викликати між BeginMode3D/EndMode3D (бажано всередині BeginShaderMode(fog)).</summary>
    public void Draw(Vector3 camPos, float maxDist = 24f)
    {
        float md2 = maxDist * maxDist;
        foreach (var s in Solids)
        {
            var c = s.Center;
            if (Vector3.DistanceSquared(c, camPos) > md2 + 60f) continue;
            Gfx.DrawBox(s.Bounds, s.Top, s.Side, s.Bottom, s.Tile, FloorTint(s.Floor));
        }
        foreach (var d in Doors)
        {
            if (d.Hidden || Vector3.DistanceSquared(d.Center, camPos) > md2) continue;
            var h = d.Hinge;
            Rlgl.PushMatrix();
            Rlgl.Translatef(h.X, h.Y, h.Z);
            Rlgl.Rotatef(d.BaseAngle + d.SwingSign * 90f * d.Open, 0f, 1f, 0f);
            Gfx.DrawBox(new BoundingBox(new Vector3(0f, 0f, -0.03f), new Vector3(d.Width, d.Height, 0.03f)),
                        d.Texture, d.Texture, d.Texture, 0.8f, FloorTint(d.Floor));
            Rlgl.PopMatrix();
        }
        foreach (var f in Furnitures)
        {
            if (Vector3.DistanceSquared(f.Pos, camPos) > md2) continue;
            if (f.Model.HasValue)
            {
                Raylib.DrawModelEx(f.Model.Value, f.Pos + new Vector3(0, f.Elev, 0), Vector3.UnitY, f.RotY, Vector3.One, Gfx.White);
                continue;
            }
            Rlgl.PushMatrix();
            Rlgl.Translatef(f.Pos.X, f.Pos.Y + f.Elev, f.Pos.Z);
            Rlgl.Rotatef(f.RotY, 0f, 1f, 0f);
            Gfx.DrawBox(new BoundingBox(new Vector3(-f.Size.X * 0.5f, 0f, -f.Size.Z * 0.5f), new Vector3(f.Size.X * 0.5f, f.Size.Y, f.Size.Z * 0.5f)),
                        f.Texture, f.Texture, f.Texture, 0.9f, FloorTint(f.Floor));
            Rlgl.PopMatrix();
        }
    }
}

/// <summary>Легка обгортка навколо FloorPatch, щоб PlayerController/EnemyAI читали прапорці (скрип, гнила дошка).</summary>
public readonly struct FloatPatchInfo
{
    public readonly FloorPatch Patch;
    public FloatPatchInfo(FloorPatch p) { Patch = p; }
    public bool Creaky => Patch.Creaky;
    public bool Breakable => Patch.Breakable;
    public float Y => Patch.Y;
    public void Break() => Patch.Broken = true;
}
