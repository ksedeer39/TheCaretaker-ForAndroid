// ============================================================================
//  ItemsAndPuzzles.cs — предмети, шум, пастки, головоломки та система взаємодії
//  Ланцюжок втечі:
//    Hammer (верстак, гараж*) -> розбити дошки          *гараж відчиняє MasterKey
//    CuttingPliers (полиця у ванній) -> перерізати дроти
//    Screwdriver (кухня) -> відкрутити навісний замок (утримувати E)
//    MasterKey (клітка з вороном, горище) -> замочна щілина; ворон верещить!
//    Cogwheels (сауна) -> полагодити гільйотину; Melon (їдальня) -> розрубати -> SafeKey
//    SafeKey -> сейф у підвалі -> записка з кодом -> кодовий замок
//    Колодязь -> ShedKey -> сарай -> BearTrap.   Teddy відволікає сторожиху, Crossbow оглушує.
// ============================================================================
using System.Numerics;
using Raylib_cs;

namespace StealthHorror;

public enum NoiseKind { Generic, Footstep, Thrown, Teddy, Lure, Loud }

public readonly record struct NoiseEvent(Vector3 Pos, float Radius, NoiseKind Kind);

public sealed class NoiseBus
{
    public readonly List<NoiseEvent> Pending = new();
    public void Emit(Vector3 pos, float radius, NoiseKind kind = NoiseKind.Generic) =>
        Pending.Add(new NoiseEvent(pos, radius, kind));
}

public sealed class Item
{
    public string Id = "", Name = "", ModelFile = "";
    public Vector3 Pos, Vel, Home;
    public bool Held, Flying, Lying;
    public float LandNoise = 1f;
    public float PickupNoise;
    public bool PickupNoiseUsed;
    public int Charges;
    public float Spin;
    public Model? Model;
    public Color Fallback = new Color(150, 150, 150, 255);
    public Vector3 FallbackSize = new(0.2f, 0.2f, 0.2f);
}

public sealed class Trap
{
    public Vector3 Pos;
    public bool Armed = true;
    public bool PlayerOwned;
    public float Age;
}

/// <summary>Увесь стан світу, спільний для гравця, ворога, предметів і головоломок.</summary>
public sealed class World
{
    public HouseMap Map = null!;
    public Player Player = null!;
    public Caretaker Enemy = null!;
    public Puzzles Puz = null!;
    public Interactor Inter = null!;
    public Sfx Sfx = null!;
    public readonly NoiseBus Noise = new();
    public readonly List<Item> Items = new();
    public readonly List<Trap> Traps = new();
    public readonly List<string> Notes = new();
    public int Day = 1;
    public float Time;
    public string Message = "";
    public float MessageTime;
    public bool CaughtPending;

    public void Say(string s, float secs = 4f) { Message = s; MessageTime = secs; }
    public void PlayerCaught() { CaughtPending = true; }
}

// ----------------------------------------------------------------------------
//  Геометричні утиліти
// ----------------------------------------------------------------------------
public static class Geo
{
    private static bool Slab(float o, float d, float mn, float mx, ref float t0, ref float t1)
    {
        if (MathF.Abs(d) < 1e-6f) return o >= mn && o <= mx;
        float a = (mn - o) / d, b = (mx - o) / d;
        if (a > b) (a, b) = (b, a);
        if (a > t0) t0 = a;
        if (b < t1) t1 = b;
        return t0 <= t1;
    }

    /// <summary>Промінь проти AABB. Якщо початок усередині — false.</summary>
    public static bool RayBox(Vector3 o, Vector3 d, BoundingBox b, out float t)
    {
        t = 0f;
        if (Inside(b, o)) return false;
        float t0 = 0f, t1 = float.MaxValue;
        if (!Slab(o.X, d.X, b.Min.X, b.Max.X, ref t0, ref t1)) return false;
        if (!Slab(o.Y, d.Y, b.Min.Y, b.Max.Y, ref t0, ref t1)) return false;
        if (!Slab(o.Z, d.Z, b.Min.Z, b.Max.Z, ref t0, ref t1)) return false;
        t = t0;
        return true;
    }

    public static bool Inside(BoundingBox b, Vector3 p) =>
        p.X > b.Min.X && p.X < b.Max.X && p.Y > b.Min.Y && p.Y < b.Max.Y && p.Z > b.Min.Z && p.Z < b.Max.Z;

    public static BoundingBox Around(Vector3 c, Vector3 half) => new BoundingBox(c - half, c + half);
    public static BoundingBox Grow(BoundingBox b, float g) => new BoundingBox(b.Min - new Vector3(g), b.Max + new Vector3(g));

    /// <summary>Чи перетинає відрізок стіни/колони (не ґрати й не меблі).</summary>
    public static bool WallBlocked(HouseMap map, Vector3 a, Vector3 b)
    {
        int steps = Math.Max(2, (int)(Vector3.Distance(a, b) / 0.15f));
        for (int i = 1; i < steps; i++)
        {
            Vector3 p = Vector3.Lerp(a, b, (float)i / steps);
            foreach (var s in map.Solids)
            {
                if (!s.Collides || s.Tag == "rail") continue;
                if (Inside(s.Bounds, p)) return true;
            }
        }
        return false;
    }

    /// <summary>Відстань уздовж променя до сфери, або -1.</summary>
    public static float RaySphere(Vector3 o, Vector3 d, Vector3 c, float r)
    {
        Vector3 oc = o - c;
        float b = Vector3.Dot(oc, d);
        float cc = Vector3.Dot(oc, oc) - r * r;
        float disc = b * b - cc;
        if (disc < 0f) return -1f;
        float t = -b - MathF.Sqrt(disc);
        return t >= 0f ? t : -1f;
    }

    public static float Flat(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X, dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    public static float MoveToward(float v, float target, float maxDelta) =>
        MathF.Abs(target - v) <= maxDelta ? target : v + MathF.Sign(target - v) * maxDelta;
}

// ----------------------------------------------------------------------------
//  Створення предметів
// ----------------------------------------------------------------------------
public static class ItemFactory
{
    /// <summary>Завантажувач моделей (виставляє Game), щоб предмети, створені під час гри, теж мали моделі.</summary>
    public static Func<string, Model?> Loader = _ => null;

    public static (string name, string model, bool lying, Color col, Vector3 size) Meta(string id) => id switch
    {
        "Hammer" => ("Hammer", "hammer.glb", true, new Color(120, 90, 60, 255), new Vector3(0.3f, 0.05f, 0.05f)),
        "CuttingPliers" => ("Cutting pliers", "cutting_pliers.glb", true, new Color(150, 40, 40, 255), new Vector3(0.2f, 0.04f, 0.04f)),
        "MasterKey" => ("Master key", "master_key.glb", true, new Color(200, 160, 60, 255), new Vector3(0.15f, 0.03f, 0.03f)),
        "SafeKey" => ("Safe key", "safe_key.glb", true, new Color(160, 170, 180, 255), new Vector3(0.12f, 0.03f, 0.03f)),
        "ShedKey" => ("Shed key", "safe_key.glb", true, new Color(130, 100, 60, 255), new Vector3(0.12f, 0.03f, 0.03f)),
        "Screwdriver" => ("Screwdriver", "screwdriver.glb", true, new Color(220, 190, 50, 255), new Vector3(0.22f, 0.04f, 0.04f)),
        "Cogwheels" => ("Cogwheels", "cogwheels.glb", false, new Color(170, 140, 70, 255), new Vector3(0.2f, 0.03f, 0.2f)),
        "Melon" => ("Melon", "melon.glb", false, new Color(60, 140, 60, 255), new Vector3(0.4f, 0.36f, 0.4f)),
        "Teddy" => ("Teddy bear", "teddy.glb", false, new Color(150, 100, 60, 255), new Vector3(0.25f, 0.4f, 0.22f)),
        "BearTrap" => ("Bear trap", "bear_trap.glb", false, new Color(110, 80, 60, 255), new Vector3(0.4f, 0.08f, 0.4f)),
        "Crossbow" => ("Crossbow", "", false, new Color(90, 60, 40, 255), new Vector3(0.6f, 0.1f, 0.7f)),
        _ => (id, "", false, new Color(150, 150, 150, 255), new Vector3(0.2f, 0.2f, 0.2f)),
    };

    public static Item Make(string id, Vector3 pos, Func<string, Model?> loader)
    {
        var m = Meta(id);
        var it = new Item
        {
            Id = id, Name = m.name, ModelFile = m.model, Lying = m.lying, Fallback = m.col, FallbackSize = m.size,
            Pos = pos, Home = pos
        };
        if (m.model.Length > 0) it.Model = loader(m.model);
        if (id == "Crossbow") it.Charges = 3;
        return it;
    }

    public static void SpawnAll(World w, Func<string, Model?> loader)
    {
        w.Items.Clear();
        foreach (var s in w.Map.ItemSpawns)
        {
            var it = Make(s.Item, s.Pos, loader);
            if (s.Noisy) it.PickupNoise = 24f;      // з клітки крук верещить - сторожиха чує
            w.Items.Add(it);
        }
    }
}

// ----------------------------------------------------------------------------
//  Фізика предметів, що летять / падають
// ----------------------------------------------------------------------------
public static class ItemPhysics
{
    private static float BaseNoise(string id) => id switch
    {
        "Melon" => 17f, "Hammer" => 15f, "Cogwheels" => 13f, "Crossbow" => 14f, "BearTrap" => 14f,
        "Teddy" => 8f, "Screwdriver" => 12f, "CuttingPliers" => 12f, _ => 10f
    };

    public static void Update(World w, float dt)
    {
        foreach (var it in w.Items)
        {
            if (it.Held || !it.Flying) continue;
            Vector3 prev = it.Pos;
            it.Vel = new Vector3(it.Vel.X, it.Vel.Y - 16f * dt, it.Vel.Z);
            Vector3 next = prev + it.Vel * dt;
            it.Spin += 360f * dt;

            if (w.Map.Blocked(new Vector3(next.X, next.Y - 0.35f, next.Z), 0.12f, 0.9f))
            {
                it.Vel = new Vector3(-it.Vel.X * 0.2f, it.Vel.Y, -it.Vel.Z * 0.2f);
                next = new Vector3(prev.X, next.Y, prev.Z);
            }

            float ground = w.Map.SurfaceY(new Vector3(next.X, prev.Y, next.Z), 0f);
            foreach (var f in w.Map.Furnitures)
            {
                if (!f.Collides) continue;
                var b = f.Bounds;
                float top = b.Max.Y;
                if (next.X > b.Min.X && next.X < b.Max.X && next.Z > b.Min.Z && next.Z < b.Max.Z &&
                    prev.Y >= top - 0.02f && next.Y <= top && top > ground)
                    ground = top;
            }

            if (!float.IsNegativeInfinity(ground) && next.Y <= ground)
            {
                it.Pos = new Vector3(next.X, ground, next.Z);
                float speed = MathF.Abs(it.Vel.Y) + new Vector2(it.Vel.X, it.Vel.Z).Length();
                it.Vel = Vector3.Zero;
                it.Flying = false;
                float radius = BaseNoise(it.Id) * Math.Clamp(speed / 10f, 0.25f, 1f) * it.LandNoise;
                w.Sfx.PlayAt("thud", it.Pos, w.Player.Pos, 40f, it.Id == "Teddy" ? 1.6f : 1.0f);
                if (radius > 1.5f)
                    w.Noise.Emit(it.Pos, radius, it.Id == "Teddy" ? NoiseKind.Teddy : NoiseKind.Thrown);
                continue;
            }
            it.Pos = next;
            if (it.Pos.Y < -25f) { it.Pos = it.Home; it.Flying = false; it.Vel = Vector3.Zero; }
        }
    }
}

// ----------------------------------------------------------------------------
//  Стан головоломок
// ----------------------------------------------------------------------------
public sealed class Puzzles
{
    public int BoardHits, WiresCut;
    public bool BoardsRemoved, PadlockOff, CodeSolved, KeyUnlocked;
    public bool GuillotineFixed, SafeOpen, WellUsed, SecretRevealed, FrontOpened;
    public bool NightstandRead, ChestRead;
    public string Code = "0000";
    public bool MicrowaveOn;
    public float MicrowaveT;

    private readonly Dictionary<DoorDef, float> doorTarget = new();
    private readonly Dictionary<string, float> partOpen = new(), partTarget = new(), partClose = new();

    public int LocksLeft => (BoardsRemoved ? 0 : 1) + (PadlockOff ? 0 : 1) + (CodeSolved ? 0 : 1) +
                            (WiresCut >= 3 ? 0 : 1) + (KeyUnlocked ? 0 : 1);
    public bool AllLocksOff => LocksLeft == 0;

    public void Init(World w)
    {
        Code = Random.Shared.Next(1000, 10000).ToString();
        foreach (var d in w.Map.Doors)
        {
            if (d.Lock == LockKind.None && d.Id != "BackDoor" && d.Id != "SaunaDoor" && d.Id != "Front" && !d.Hidden)
            { d.Open = 1f; doorTarget[d] = 1f; }
            else { d.Open = 0f; doorTarget[d] = 0f; }
        }
    }

    public void SetDoor(DoorDef d, bool open) => doorTarget[d] = open ? 1f : 0f;
    public bool DoorWantsOpen(DoorDef d) => doorTarget.TryGetValue(d, out var v) && v > 0.5f;

    public float PartOpen(string id) => partOpen.TryGetValue(id, out var v) ? v : 0f;
    public void SetPart(string id, float target) { partTarget[id] = target; partClose.Remove(id); }
    public void Pulse(string id, float secs) { partTarget[id] = 1f; partClose[id] = secs; }

    public void Update(World w, float dt)
    {
        foreach (var kv in doorTarget.ToList())
            kv.Key.Open = Geo.MoveToward(kv.Key.Open, kv.Value, dt * 2.4f);

        foreach (var id in partTarget.Keys.ToList())
        {
            if (partClose.TryGetValue(id, out var t))
            {
                t -= dt;
                if (t <= 0f) { partClose.Remove(id); partTarget[id] = 0f; } else partClose[id] = t;
            }
            partOpen[id] = Geo.MoveToward(PartOpen(id), partTarget[id], dt * 3f);
        }

        if (MicrowaveOn)
        {
            MicrowaveT -= dt;
            if (MicrowaveT <= 0f)
            {
                MicrowaveOn = false;
                var mw = w.Map.Furnitures.FirstOrDefault(f => f.Type == FurnitureType.Microwave);
                if (mw != null)
                {
                    w.Sfx.PlayAt("ding", mw.Pos, w.Player.Pos, 45f, 1f);
                    w.Noise.Emit(mw.Pos + new Vector3(0f, 1f, 0f), 22f, NoiseKind.Lure);
                }
            }
        }

        // пастки
        var p = w.Player;
        var e = w.Enemy;
        foreach (var t in w.Traps)
        {
            t.Age += dt;
            if (!t.Armed) continue;
            if (t.PlayerOwned)
            {
                if (e.State != EnemyState.Stunned && Geo.Flat(e.Pos, t.Pos) < 0.6f && MathF.Abs(e.Pos.Y - t.Pos.Y) < 0.9f)
                {
                    t.Armed = false;
                    e.Stun(8f);
                    w.Sfx.PlayAt("snap", t.Pos, p.Pos, 40f, 1f);
                    w.Say("She stepped into your trap!");
                }
            }
            else if (!p.Hidden && p.Grounded && Geo.Flat(p.Pos, t.Pos) < 0.5f && MathF.Abs(p.Pos.Y - t.Pos.Y) < 0.7f)
            {
                t.Armed = false;
                p.Stun = 4.5f;
                w.Sfx.Play("snap", 1f);
                w.Noise.Emit(t.Pos, 22f, NoiseKind.Loud);
                w.Say("A bear trap! You are stuck - she heard it!");
            }
        }
        w.Traps.RemoveAll(t => !t.Armed && t.Age > 25f);
    }
}

// ----------------------------------------------------------------------------
//  Система взаємодії (E, G, Q, ЛКМ)
// ----------------------------------------------------------------------------
public sealed class Interactor
{
    private sealed class Cand
    {
        public string Key = "";
        public string Prompt = "";
        public BoundingBox Box;
        public float Reach = 2.4f;
        public Action? Act;
        public float Hold;
    }

    private readonly World w;
    private readonly List<Cand> cands = new();
    private float hold, holdNoiseT;
    private string holdKey = "";

    public string Prompt = "";
    public float HoldProgress;
    public bool KeypadOpen;
    public string Entry = "";

    public Interactor(World world) { w = world; }

    private static string NiceKey(string? id) => id switch
    {
        "MasterKey" => "the master key", "ShedKey" => "the shed key", "SafeKey" => "the safe key", _ => "a key"
    };

    public void Update(float dt)
    {
        Prompt = ""; HoldProgress = 0f;
        var p = w.Player;
        if (KeypadOpen) { UpdateKeypad(); return; }
        if (p.Frozen || p.Climbing || p.Stun > 0f) { hold = 0f; return; }

        bool ePressed = In.Pressed(KeyboardKey.E), eDown = In.Down(KeyboardKey.E);

        if (p.Hidden)
        {
            Prompt = "E: leave the hiding spot";
            if (ePressed) LeaveHiding();
            return;
        }

        if (p.Held != null)
        {
            if (In.Pressed(KeyboardKey.Q)) Drop();
            else if (In.Pressed(KeyboardKey.G) || In.MouseP(MouseButton.Right)) Throw();
            else if (In.MouseP(MouseButton.Left)) UseHeld();
        }

        cands.Clear();
        BuildCandidates();

        Vector3 eye = p.EyePosition, fwd = p.Forward;
        Cand? best = null;
        float bt = float.MaxValue;
        foreach (var c in cands)
        {
            if (!Geo.RayBox(eye, fwd, c.Box, out float t)) continue;
            if (t > c.Reach || t >= bt) continue;
            if (Geo.WallBlocked(w.Map, eye, eye + fwd * t)) continue;
            best = c; bt = t;
        }
        if (best == null) { hold = 0f; return; }

        Prompt = best.Prompt;
        if (best.Hold > 0f)
        {
            if (eDown)
            {
                if (holdKey != best.Key) { hold = 0f; holdKey = best.Key; holdNoiseT = 0f; }
                hold += dt;
                holdNoiseT -= dt;
                if (holdNoiseT <= 0f) { holdNoiseT = 0.8f; w.Noise.Emit(p.Pos, 3.5f); w.Sfx.Play("click", 0.4f); }
                HoldProgress = hold / best.Hold;
                if (hold >= best.Hold) { hold = 0f; holdKey = ""; best.Act?.Invoke(); }
            }
            else hold = 0f;
        }
        else
        {
            hold = 0f;
            if (ePressed) best.Act?.Invoke();
        }
    }

    // ------------------------------------------------------------------ кандидати
    private void AddLock(string key, string anchor, string prompt, Action? act, float holdSecs = 0f)
    {
        Vector3 a = w.Map.Anchors[anchor];
        cands.Add(new Cand { Key = key, Prompt = prompt, Act = act, Hold = holdSecs, Reach = 2.9f,
                             Box = Geo.Around(a, new Vector3(0.26f, 0.22f, 0.3f)) });
    }

    private void BuildCandidates()
    {
        var p = w.Player; var map = w.Map; var pz = w.Puz;
        Item? held = p.Held;
        string hid = held?.Id ?? "";

        // --- предмети ---
        foreach (var it in w.Items)
        {
            if (it.Held || it.Flying) continue;
            var itc = it;
            cands.Add(new Cand
            {
                Key = "item:" + it.Id, Reach = 2.6f,
                Prompt = (held != null ? "E: swap for " : "E: pick up ") + it.Name,
                Box = Geo.Around(it.Pos + new Vector3(0f, 0.12f, 0f), new Vector3(0.3f)),
                Act = () => PickUp(itc)
            });
        }

        // --- двері ---
        foreach (var d in map.Doors)
        {
            if (d.Hidden || d.Id == "Front") continue;
            var dd = d;
            var c = new Cand { Key = "door:" + d.Id, Reach = 2.5f, Box = Geo.Grow(d.ClosedBounds, 0.2f) };
            if (d.Lock != LockKind.None)
            {
                if (held != null && held.Id == d.KeyId) { c.Prompt = "E: unlock with " + held.Name; c.Act = () => UnlockDoor(dd); }
                else { c.Prompt = "Locked (needs " + NiceKey(d.KeyId) + ")"; c.Act = () => w.Say("It is locked."); }
            }
            else
            {
                c.Prompt = d.Open > 0.5f ? "E: close the door" : "E: open the door";
                c.Act = () => ToggleDoor(dd);
            }
            cands.Add(c);
        }

        // --- вхідні двері: п'ять замків ---
        if (!pz.BoardsRemoved)
            AddLock("boards", "Lock_Boards",
                hid == "Hammer" ? $"E: smash the boards ({3 - pz.BoardHits} hits left)" : "Boards nailed across the door (needs a hammer)",
                hid == "Hammer" ? SmashBoards : null);
        if (!pz.PadlockOff)
            AddLock("padlock", "Lock_Padlock",
                hid == "Screwdriver" ? "Hold E: unscrew the padlock hasp" : "Padlock hasp (needs a screwdriver)",
                hid == "Screwdriver" ? RemovePadlock : null, hid == "Screwdriver" ? 3f : 0f);
        if (!pz.CodeSolved)
            AddLock("code", "Lock_Code", "E: enter the 4-digit code", () => { KeypadOpen = true; Entry = ""; });
        if (pz.WiresCut < 3)
            AddLock("wires", "Lock_Wires",
                hid == "CuttingPliers" ? $"E: cut a wire ({3 - pz.WiresCut} left)" : "Live wires (needs cutting pliers)",
                hid == "CuttingPliers" ? CutWire : null);
        if (!pz.KeyUnlocked)
            AddLock("keyhole", "Lock_Keyhole",
                hid == "MasterKey" ? "E: turn the master key" : "Big lock (needs the master key)",
                hid == "MasterKey" ? TurnKey : null);

        var fd = map.FrontDoor;
        var fc = new Cand { Key = "front", Reach = 3f, Box = Geo.Grow(fd.ClosedBounds, 0.1f) };
        if (pz.AllLocksOff)
        {
            fc.Prompt = pz.FrontOpened ? "The door is open - RUN!" : "E: OPEN THE FRONT DOOR";
            fc.Act = OpenFront;
        }
        else { fc.Prompt = $"Front door: {pz.LocksLeft} of 5 locks left"; fc.Act = () => w.Say($"{pz.LocksLeft} locks are still holding the door."); }
        cands.Add(fc);

        // --- меблі ---
        foreach (var f in map.Furnitures)
        {
            var ff = f;
            var box = Geo.Grow(f.Bounds, 0.15f);
            switch (f.Type)
            {
                case FurnitureType.WardrobeSecret when !pz.SecretRevealed:
                    cands.Add(new Cand { Key = "furn:" + f.Id, Prompt = "E: push the wardrobe", Box = box, Reach = 2.5f, Act = RevealSecret });
                    break;
                case FurnitureType.Bed:
                case FurnitureType.Wardrobe:
                case FurnitureType.WardrobeSecret:
                    if (f.Hideable)
                        cands.Add(new Cand { Key = "furn:" + f.Id, Box = box, Reach = 2.5f, Act = () => Hide(ff),
                            Prompt = f.Type == FurnitureType.Bed ? "E: hide under the bed" : "E: hide in the wardrobe" });
                    break;
                case FurnitureType.Nightstand:
                    cands.Add(new Cand { Key = "furn:" + f.Id, Prompt = "E: open the drawer", Box = box, Reach = 2.5f, Act = ReadNightstand });
                    break;
                case FurnitureType.Chest:
                    cands.Add(new Cand { Key = "furn:" + f.Id, Prompt = "E: open the chest", Box = box, Reach = 2.5f, Act = () => ReadChest(ff) });
                    break;
                case FurnitureType.Piano:
                    cands.Add(new Cand { Key = "furn:" + f.Id, Prompt = "E: touch the piano keys", Box = box, Reach = 2.5f, Act = () => PlayPiano(ff) });
                    break;
                case FurnitureType.Fridge:
                    cands.Add(new Cand { Key = "furn:" + f.Id, Prompt = "E: open the fridge", Box = box, Reach = 2.5f, Act = () => OpenFridge(ff) });
                    break;
                case FurnitureType.Microwave:
                    cands.Add(new Cand { Key = "furn:" + f.Id, Box = box, Reach = 2.5f,
                        Prompt = pz.MicrowaveOn ? "Microwave is running..." : "E: start the microwave (rings in 8 s)",
                        Act = () => StartMicrowave() });
                    break;
                case FurnitureType.Safe:
                    if (pz.SafeOpen)
                        cands.Add(new Cand { Key = "furn:" + f.Id, Prompt = "E: read the note in the safe", Box = box, Reach = 2.5f,
                            Act = () => w.Say("Note: \"The door code is " + pz.Code + ".\"", 6f) });
                    else if (hid == "SafeKey")
                        cands.Add(new Cand { Key = "furn:" + f.Id, Prompt = "E: open the safe", Box = box, Reach = 2.5f, Act = () => OpenSafe(ff) });
                    else
                        cands.Add(new Cand { Key = "furn:" + f.Id, Prompt = "Safe (needs a key)", Box = box, Reach = 2.5f,
                            Act = () => w.Say("A heavy safe. The keyhole is small.") });
                    break;
                case FurnitureType.Hatch:
                    if (p.Pos.Y > -1f)
                        cands.Add(new Cand { Key = "hatch", Prompt = "E: climb down into the hatch", Reach = 3f,
                            Box = Geo.Grow(f.Bounds, 0.35f), Act = ClimbDown });
                    break;
            }
        }

        // драбина знизу
        if (p.Pos.Y < -1f && p.Pos.Z > 18f)
            cands.Add(new Cand { Key = "ladder", Prompt = "E: climb up the ladder", Reach = 2.5f,
                Box = Geo.Around(new Vector3(9.5f, -1.6f, 19.45f), new Vector3(0.45f, 1.6f, 0.08f)), Act = ClimbUp });

        // гільйотина
        Vector3 ga = map.Anchors["Guillotine"] + new Vector3(0f, 1.0f, 0f);
        var gc = new Cand { Key = "guillotine", Reach = 3f, Box = Geo.Around(ga, new Vector3(0.7f, 1.0f, 0.7f)) };
        if (!pz.GuillotineFixed)
        {
            if (hid == "Cogwheels") { gc.Prompt = "E: install the cogwheels"; gc.Act = FixGuillotine; }
            else { gc.Prompt = "Guillotine (the mechanism has no gears)"; gc.Act = () => w.Say("The blade is stuck. Some cogwheels are missing."); }
        }
        else if (hid == "Melon") { gc.Prompt = "E: put the melon under the blade"; gc.Act = SplitMelon; }
        else { gc.Prompt = "Guillotine (ready)"; gc.Act = () => w.Say("The blade is ready. Something needs to be cut."); }
        cands.Add(gc);

        // колодязь
        cands.Add(new Cand
        {
            Key = "well", Reach = 3f, Box = Geo.Around(map.Anchors["WellHandle"], new Vector3(0.6f, 0.5f, 0.4f)),
            Prompt = pz.WellUsed ? "The bucket is empty" : "E: turn the crank",
            Act = TurnCrank
        });
    }

    // ------------------------------------------------------------------ дії
    private void Say(string s, float secs = 4f) => w.Say(s, secs);

    private void PickUp(Item it)
    {
        var p = w.Player;
        if (p.Held != null) DropHeld(0.35f);
        it.Held = true; it.Flying = false;
        p.Held = it;
        w.Sfx.Play("pickup", 0.7f);
        if (it.PickupNoise > 0f && !it.PickupNoiseUsed)
        {
            it.PickupNoiseUsed = true;
            w.Sfx.PlayAt("scream", it.Pos, p.Pos, 60f, 1.1f);
            w.Noise.Emit(it.Pos, it.PickupNoise, NoiseKind.Loud);
            Say("The raven shrieks! She heard it!");
        }
        else Say("Picked up: " + it.Name, 2f);
    }

    private void DropHeld(float landNoise)
    {
        var p = w.Player;
        var it = p.Held;
        if (it == null) return;
        it.Held = false; it.Flying = true; it.LandNoise = landNoise;
        it.Pos = p.Pos + p.FlatForward * 0.5f + new Vector3(0f, 0.9f, 0f);
        it.Vel = p.FlatForward * 1.2f;
        p.Held = null;
    }

    private void Drop() { DropHeld(0.35f); Say("Dropped.", 1.5f); }

    private void Throw()
    {
        var p = w.Player;
        var it = p.Held;
        if (it == null) return;
        it.Held = false; it.Flying = true; it.LandNoise = 1f;
        it.Pos = p.EyePosition + p.Forward * 0.4f + new Vector3(0f, -0.15f, 0f);
        it.Vel = p.Forward * 9f + new Vector3(0f, 2.2f, 0f);
        p.Held = null;
        w.Sfx.Play("click", 0.4f);
    }

    private void UseHeld()
    {
        var p = w.Player;
        var it = p.Held;
        if (it == null) return;
        if (it.Id == "Crossbow") Fire(it);
        else if (it.Id == "BearTrap") PlaceTrap(it);
    }

    private void Fire(Item cb)
    {
        var p = w.Player;
        if (cb.Charges <= 0) { Say("The crossbow is empty."); return; }
        cb.Charges--;
        w.Sfx.Play("shoot", 0.9f);
        w.Noise.Emit(p.Pos, 13f, NoiseKind.Loud);
        Vector3 eye = p.EyePosition, fwd = p.Forward;
        var e = w.Enemy;
        float t = Geo.RaySphere(eye, fwd, e.Pos + new Vector3(0f, 0.95f, 0f), 0.55f);
        if (t > 0f && t < 25f && !Geo.WallBlocked(w.Map, eye, eye + fwd * t))
        {
            e.Stun(10f);
            Say("Direct hit! She is down for a moment. Bolts left: " + cb.Charges);
        }
        else Say("Missed. Bolts left: " + cb.Charges);
    }

    private void PlaceTrap(Item it)
    {
        var p = w.Player;
        w.Traps.Add(new Trap { Pos = p.Pos + p.FlatForward * 0.9f, PlayerOwned = true });
        w.Items.Remove(it);
        p.Held = null;
        w.Sfx.Play("snap", 0.35f);
        Say("Trap set. If she walks over it, she is stuck.");
    }

    private void ToggleDoor(DoorDef d)
    {
        bool open = d.Open > 0.5f;
        w.Puz.SetDoor(d, !open);
        w.Sfx.Play(open ? "door" : "door", 0.6f, open ? 1.1f : 0.9f);
        w.Noise.Emit(d.Center, open ? 6f : 3.5f);
    }

    private void UnlockDoor(DoorDef d)
    {
        d.Lock = LockKind.None;
        w.Puz.SetDoor(d, true);
        w.Sfx.Play("click", 0.8f);
        w.Noise.Emit(d.Center, 3f);
        Say("Unlocked.", 2f);
    }

    private void Hide(Furniture f)
    {
        var p = w.Player;
        p.HiddenIn = f;
        p.Pos = new Vector3(f.Pos.X, f.Pos.Y, f.Pos.Z);
        p.Crouching = false; p.Moving = false;
        w.Puz.Pulse(f.Id, 1.2f);
        w.Sfx.Play("door", 0.4f);
        w.Enemy.NotifyHide(f);
    }

    private void LeaveHiding()
    {
        var p = w.Player;
        var f = p.HiddenIn;
        if (f == null) return;
        Vector3 side = new Vector3(f.Front.Z, 0f, -f.Front.X);
        Vector3[] tries =
        {
            f.Front * (f.Size.Z * 0.5f + 0.6f), -f.Front * (f.Size.Z * 0.5f + 0.6f),
            side * (f.Size.X * 0.5f + 0.6f), -side * (f.Size.X * 0.5f + 0.6f),
        };
        Vector3 spot = f.EntryPoint;
        foreach (var t in tries)
        {
            Vector3 np = new Vector3(f.Pos.X + t.X, f.Pos.Y, f.Pos.Z + t.Z);
            if (!w.Map.Blocked(np, Player.Radius, Player.StandHeight)) { spot = np; break; }
        }
        p.HiddenIn = null;
        p.Pos = new Vector3(spot.X, f.Pos.Y, spot.Z);
        p.VelY = 0f; p.Grounded = true;
        w.Puz.Pulse(f.Id, 1f);
        w.Sfx.Play("door", 0.4f);
    }

    private void RevealSecret()
    {
        w.Map.RevealSecretPassage();
        w.Puz.SecretRevealed = true;
        w.Sfx.Play("scrape", 1f);
        w.Noise.Emit(w.Player.Pos, 12f, NoiseKind.Loud);
        Say("The wardrobe slides away: there is a door behind it.");
    }

    private void ReadNightstand()
    {
        Say("Note: \"She is blind, but hears everything. Crouch (Ctrl). Hide before she sees you. " +
            "Five locks hold the front door.\"", 7f);
        w.Sfx.Play("click", 0.5f);
        if (!w.Puz.NightstandRead) { w.Puz.NightstandRead = true; w.Notes.Add("Front door: boards, padlock, code, wires, big lock."); }
    }

    private void ReadChest(Furniture f)
    {
        w.Puz.Pulse(f.Id, 2.5f);
        w.Sfx.Play("door", 0.5f);
        Say("Note: \"Cogwheels fix the guillotine. The melon is not a melon. The safe key is inside.\"", 7f);
        if (!w.Puz.ChestRead) { w.Puz.ChestRead = true; w.Notes.Add("Cogwheels -> guillotine -> cut the melon -> safe key."); }
    }

    private void PlayPiano(Furniture f)
    {
        float[] pitches = { 0.7f, 0.8f, 0.9f, 1.0f, 1.12f, 1.26f };
        w.Sfx.Play("piano", 1f, pitches[Random.Shared.Next(pitches.Length)]);
        w.Noise.Emit(f.Pos + new Vector3(0f, 1f, 0f), 18f, NoiseKind.Lure);
        Say("The piano rings through the house...", 2.5f);
    }

    private void OpenFridge(Furniture f)
    {
        w.Sfx.Play("door", 0.5f);
        w.Noise.Emit(f.Pos, 4f);
        Say("Empty. Something rotten, long ago.", 3f);
    }

    private void StartMicrowave()
    {
        var pz = w.Puz;
        if (pz.MicrowaveOn) return;
        pz.MicrowaveOn = true; pz.MicrowaveT = 8f;
        w.Sfx.Play("click", 0.8f);
        Say("Microwave started. It will ring in 8 seconds - a good lure.", 4f);
    }

    private void OpenSafe(Furniture f)
    {
        var pz = w.Puz;
        pz.SafeOpen = true;
        pz.SetPart(f.Id, 1f);
        w.Sfx.Play("door", 0.8f);
        w.Noise.Emit(f.Pos, 8f);
        w.Notes.Add("Front door code: " + pz.Code);
        Say("Inside the safe: a note. \"The door code is " + pz.Code + ".\"", 7f);
    }

    private void FixGuillotine()
    {
        var p = w.Player;
        var it = p.Held;
        if (it != null) { w.Items.Remove(it); p.Held = null; }
        w.Puz.GuillotineFixed = true;
        w.Sfx.Play("bang", 0.8f);
        w.Noise.Emit(p.Pos, 9f);
        Say("The cogwheels click into place. The blade works again.");
    }

    private void SplitMelon()
    {
        var p = w.Player;
        var it = p.Held;
        if (it != null) { w.Items.Remove(it); p.Held = null; }
        w.Sfx.Play("bang", 1f);
        w.Noise.Emit(p.Pos, 22f, NoiseKind.Loud);
        Vector3 g = w.Map.Anchors["Guillotine"];
        var key = ItemFactory.Make("SafeKey", new Vector3(g.X, g.Y + 0.05f, g.Z + 0.5f), ItemFactory.Loader);
        w.Items.Add(key);
        Say("SPLAT! The melon splits - a key was inside! That was loud...");
    }

    private void TurnCrank()
    {
        var pz = w.Puz;
        w.Sfx.Play("creak", 1f, 0.8f);
        w.Noise.Emit(w.Map.Anchors["WellHandle"], 12f, NoiseKind.Loud);
        if (pz.WellUsed) { Say("Nothing more on the rope."); return; }
        pz.WellUsed = true;
        var key = ItemFactory.Make("ShedKey", w.Map.Anchors["WellHandle"] + new Vector3(0f, 0.1f, 0.8f), ItemFactory.Loader);
        w.Items.Add(key);
        Say("A rusty key hangs on the bucket rope.");
    }

    private void SmashBoards()
    {
        var pz = w.Puz;
        pz.BoardHits++;
        w.Sfx.Play("bang", 1f);
        w.Noise.Emit(w.Player.Pos, 20f, NoiseKind.Loud);
        if (pz.BoardHits >= 3) { pz.BoardsRemoved = true; w.Sfx.Play("crack", 1f); Say("The boards fall apart."); CheckAll(); }
        else Say($"CRACK! {3 - pz.BoardHits} more hits.", 2f);
    }

    private void RemovePadlock()
    {
        w.Puz.PadlockOff = true;
        w.Sfx.Play("click", 1f);
        Say("The padlock hasp comes off.");
        CheckAll();
    }

    private void CutWire()
    {
        var pz = w.Puz;
        pz.WiresCut++;
        w.Sfx.Play("snip", 1f);
        w.Noise.Emit(w.Player.Pos, 5f);
        Say(pz.WiresCut >= 3 ? "All wires cut." : $"Snip! {3 - pz.WiresCut} wires left.", 2f);
        if (pz.WiresCut >= 3) CheckAll();
    }

    private void TurnKey()
    {
        w.Puz.KeyUnlocked = true;
        w.Sfx.Play("click", 1f);
        w.Noise.Emit(w.Player.Pos, 3f);
        Say("The big lock turns.");
        CheckAll();
    }

    private void CheckAll()
    {
        if (w.Puz.AllLocksOff) Say("All five locks are open! Open the front door and RUN!", 6f);
    }

    private void OpenFront()
    {
        var pz = w.Puz;
        if (pz.FrontOpened) return;
        pz.FrontOpened = true;
        pz.SetDoor(w.Map.FrontDoor, true);
        w.Sfx.Play("door", 1f, 0.7f);
        w.Sfx.Play("scream", 0.6f, 0.7f);
        w.Noise.Emit(w.Map.Anchors["FrontDoor"], 40f, NoiseKind.Loud);
        Say("THE DOOR IS OPEN! RUN OUTSIDE!", 6f);
    }

    private void ClimbDown()
    {
        var p = w.Player;
        p.StartClimb(new[] { p.Pos, new Vector3(9.5f, 0f, 19.0f), new Vector3(9.5f, HouseMap.Y_BASE, 19.2f) }, 2.2f);
        w.Sfx.Play("creak", 0.5f, 1.3f);
        w.Noise.Emit(p.Pos, 4f);
    }

    private void ClimbUp()
    {
        var p = w.Player;
        p.StartClimb(new[] { p.Pos, new Vector3(9.5f, 0f, 19.2f), new Vector3(9.5f, 0f, 20.2f) }, 2.2f);
        w.Sfx.Play("creak", 0.5f, 1.3f);
        w.Noise.Emit(p.Pos, 4f);
    }

    // ------------------------------------------------------------------ кодова клавіатура
    private void UpdateKeypad()
    {
        Prompt = "Type 4 digits, Enter to confirm, Esc to cancel";
        int ch;
        while ((ch = In.CharPressed()) != 0)
            if (ch >= '0' && ch <= '9' && Entry.Length < 4) Entry += (char)ch;
        if (In.Pressed(KeyboardKey.Backspace) && Entry.Length > 0) Entry = Entry.Substring(0, Entry.Length - 1);
        if (In.Pressed(KeyboardKey.Escape)) { KeypadOpen = false; return; }
        if (In.Pressed(KeyboardKey.Enter) && Entry.Length == 4)
        {
            if (Entry == w.Puz.Code)
            {
                w.Puz.CodeSolved = true; KeypadOpen = false;
                w.Sfx.Play("ding", 0.8f);
                Say("The code lock opens.");
                CheckAll();
            }
            else
            {
                w.Sfx.Play("buzz", 0.8f);
                w.Noise.Emit(w.Player.Pos, 7f);
                Say("Wrong code.", 2f);
                Entry = "";
            }
        }
    }
}
