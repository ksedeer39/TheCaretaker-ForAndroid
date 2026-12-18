// ============================================================================
//  TouchControls.cs — сенсорне керування для Android (віртуальний джойстик, огляд пальцем,
//  кнопки дій, цифрова клавіатура для кодового замка).
//
//  Ідея: геймплейний код НЕ переписувався. Клас In (PlayerController.cs) тепер питає і
//  клавіатуру/мишу, і Touch. Touch "натискає" ті самі клавіші: W/A/S/D, E, Q, F, Shift,
//  Ctrl, Esc, Enter, Backspace та кнопки миші (ліва = використати, права = кинути).
//
//  Усі координати тут - у "віртуальних" одиницях інтерфейсу (див. Game.ComputeUi):
//  у альбомній орієнтації висота = 720, у портретній ширина = 720.
// ============================================================================
using System.Numerics;
using Raylib_cs;

namespace StealthHorror;

public enum TouchMode { Menu, Play, Keypad }

public static class Touch
{
    /// <summary>true на Android (або якщо задано змінну середовища CARETAKER_TOUCH=1).</summary>
    public static bool Enabled;

    public static TouchMode Mode = TouchMode.Menu;
    public static bool HasItem;                 // у руці є предмет -> показуємо USE / THROW / DROP
    public static float Scale = 1f;             // фізичних пікселів у одній віртуальній одиниці
    public static float VW = 1280f, VH = 720f;  // розмір екрана у віртуальних одиницях
    public static bool Portrait => VH > VW;

    // ---- вихідні значення поточного кадру --------------------------------
    public static Vector2 Look;                 // еквівалент Raylib.GetMouseDelta()
    public static bool TapPressed;              // новий дотик у режимі Menu (меню, "тапни, щоб продовжити")
    public static Vector2 TapPos;               // де саме (віртуальні координати)

    private enum Role { None, Stick, Look, Button, Key, Ignored }
    private enum Btn { Interact, Run, Crouch, Flash, Use, Throw, Drop, Pause, Count }

    private sealed class Track { public Role Role; public int Btn; public Vector2 Start, Pos, Last; }

    private static readonly Dictionary<int, Track> tracks = new();
    private static readonly HashSet<int> alive = new();
    private static readonly HashSet<int> ignore = new();
    private static readonly List<int> gone = new();
    private static readonly HashSet<KeyboardKey> kDown = new(), kPressed = new();
    private static readonly HashSet<MouseButton> mPressed = new();
    private static readonly Queue<int> chars = new();

    private static readonly bool[] bHeld = new bool[(int)Btn.Count];
    private static readonly Vector2[] bPos = new Vector2[(int)Btn.Count];
    private static readonly float[] bRad = new float[(int)Btn.Count];

    private static bool runLatch, crouchLatch;
    private static int stickId = int.MinValue;
    private static Vector2 stickOrigin, stick;
    private static TouchMode lastMode = TouchMode.Menu;

    private const float StickR = 74f;

    // ------------------------------------------------------------------ доступ для In
    public static bool Down(KeyboardKey k) => Enabled && kDown.Contains(k);
    public static bool Pressed(KeyboardKey k) => Enabled && kPressed.Contains(k);

    public static bool MousePressed(MouseButton b)
    {
        if (!Enabled) return Raylib.IsMouseButtonPressed(b);
        return mPressed.Contains(b);
    }

    public static int NextChar() => chars.Count > 0 ? chars.Dequeue() : 0;

    // ------------------------------------------------------------------ макет кнопок
    private static void Layout()
    {
        float bottom = VH - 20f;   // невеликий запас знизу під жести навігації
        float right = VW;
        void Set(Btn b, float x, float y, float r) { bPos[(int)b] = new Vector2(x, y); bRad[(int)b] = r; }

        Set(Btn.Interact, right - 125f, bottom - 130f, 60f);
        Set(Btn.Run, right - 255f, bottom - 62f, 38f);
        Set(Btn.Crouch, right - 55f, bottom - 245f, 36f);
        Set(Btn.Flash, right - 180f, bottom - 215f, 36f);
        Set(Btn.Use, right - 305f, bottom - 165f, 38f);
        Set(Btn.Throw, right - 335f, bottom - 250f, 34f);
        Set(Btn.Drop, right - 255f, bottom - 295f, 34f);
        Set(Btn.Pause, VW - 44f, 86f, 24f);      // під лічильником днів, праворуч угорі
    }

    private static bool BtnActive(int b) =>
        (Btn)b switch
        {
            Btn.Use or Btn.Throw or Btn.Drop => HasItem,
            _ => true
        };

    private static int HitButton(Vector2 p)
    {
        for (int b = 0; b < (int)Btn.Count; b++)
        {
            if (!BtnActive(b)) continue;
            float r = bRad[b] + 10f;    // трохи більша зона натискання, ніж видима
            if (Vector2.DistanceSquared(p, bPos[b]) <= r * r) return b;
        }
        return -1;
    }

    // ------------------------------------------------------------------ оновлення
    public static void Update(int physW, int physH)
    {
        kPressed.Clear(); mPressed.Clear();
        Look = Vector2.Zero; TapPressed = false;
        if (!Enabled) return;

        Layout();

        if (Mode != lastMode)
        {
            ResetAll();
            lastMode = Mode;
        }

        float shortSide = MathF.Max(1f, MathF.Min(physW, physH));
        int n = Raylib.GetTouchPointCount();
        alive.Clear();
        for (int i = 0; i < n; i++)
        {
            int id = Raylib.GetTouchPointId(i);
            Vector2 p = Raylib.GetTouchPosition(i) / Scale;
            alive.Add(id);
            if (ignore.Contains(id)) continue;

            if (!tracks.TryGetValue(id, out var t))
            {
                t = new Track { Start = p, Pos = p, Last = p };
                tracks[id] = t;
                Begin(t, id, p);
            }
            else
            {
                t.Last = t.Pos; t.Pos = p;
                if (t.Role == Role.Stick)
                {
                    Vector2 d = t.Pos - stickOrigin;
                    float len = d.Length();
                    Vector2 v = len > 0.001f ? d / MathF.Max(len, 0.001f) * MathF.Min(len, StickR) / StickR : Vector2.Zero;
                    stick = v.Length() < 0.2f ? Vector2.Zero : v;
                }
                else if (t.Role == Role.Look)
                {
                    // повний прохід по короткій стороні екрана = ~183 градуси; 0.0022 - чутливість миші в Player.Update
                    Look += (t.Pos - t.Last) * Scale * (3.2f / 0.0022f / shortSide);
                }
            }
        }
        ignore.RemoveWhere(id => !alive.Contains(id));

        gone.Clear();
        foreach (var id in tracks.Keys) if (!alive.Contains(id)) gone.Add(id);
        foreach (var id in gone) { End(tracks[id], id); tracks.Remove(id); }

        // віртуальні клавіші
        kDown.Clear();
        if (Mode == TouchMode.Play)
        {
            if (stick.Y < -0.35f) kDown.Add(KeyboardKey.W);
            if (stick.Y > 0.35f) kDown.Add(KeyboardKey.S);
            if (stick.X < -0.35f) kDown.Add(KeyboardKey.A);
            if (stick.X > 0.35f) kDown.Add(KeyboardKey.D);
            if (bHeld[(int)Btn.Interact]) kDown.Add(KeyboardKey.E);
            if (runLatch) kDown.Add(KeyboardKey.LeftShift);
            if (crouchLatch) kDown.Add(KeyboardKey.LeftControl);
        }
    }

    private static void ResetAll()
    {
        foreach (var id in alive) ignore.Add(id);      // пальці, що вже лежать на екрані, чекають відпускання
        tracks.Clear();
        stickId = int.MinValue; stick = Vector2.Zero;
        for (int i = 0; i < bHeld.Length; i++) bHeld[i] = false;
        runLatch = false;
        crouchLatch = false;
    }

    private static void Begin(Track t, int id, Vector2 p)
    {
        switch (Mode)
        {
            case TouchMode.Menu:
                t.Role = Role.None;
                TapPressed = true; TapPos = p;
                break;

            case TouchMode.Keypad:
                t.Role = Role.Key;
                KeypadTap(p);
                break;

            default:
            {
                int b = HitButton(p);
                if (b >= 0) { t.Role = Role.Button; t.Btn = b; bHeld[b] = true; PressButton((Btn)b); return; }
                if (stickId == int.MinValue && p.X < VW * 0.45f && p.Y > VH * 0.25f)
                {
                    t.Role = Role.Stick; stickId = id; stickOrigin = p; stick = Vector2.Zero;
                    return;
                }
                t.Role = Role.Look;
                break;
            }
        }
    }

    private static void End(Track t, int id)
    {
        if (t.Role == Role.Stick)
        {
            stickId = int.MinValue; stick = Vector2.Zero;
            runLatch = false;                       // біг вимикається, коли відпускаєш джойстик
        }
        else if (t.Role == Role.Button) bHeld[t.Btn] = false;
    }

    private static void PressButton(Btn b)
    {
        switch (b)
        {
            case Btn.Interact: kPressed.Add(KeyboardKey.E); break;
            case Btn.Run: runLatch = !runLatch; break;
            case Btn.Crouch: crouchLatch = !crouchLatch; break;
            case Btn.Flash: kPressed.Add(KeyboardKey.F); break;
            case Btn.Use: mPressed.Add(MouseButton.Left); break;
            case Btn.Throw: mPressed.Add(MouseButton.Right); break;
            case Btn.Drop: kPressed.Add(KeyboardKey.Q); break;
            case Btn.Pause: kPressed.Add(KeyboardKey.Escape); break;
        }
    }

    // ------------------------------------------------------------------ цифрова клавіатура
    private static Rectangle KeypadPanel() => new Rectangle(VW * 0.5f - 165f, VH * 0.5f - 235f, 330f, 470f);

    private static Rectangle KeypadKey(int row, int col)
    {
        var pn = KeypadPanel();
        const float kw = 90f, kh = 66f, gap = 10f;
        float x0 = pn.X + (pn.Width - (3 * kw + 2 * gap)) * 0.5f;
        float y0 = pn.Y + 150f;
        return new Rectangle(x0 + col * (kw + gap), y0 + row * (kh + gap), kw, kh);
    }

    private static Rectangle KeypadClose()
    {
        var pn = KeypadPanel();
        return new Rectangle(pn.X + pn.Width - 52f, pn.Y + 8f, 44f, 36f);
    }

    private static readonly string[] padLabels = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "<", "0", "OK" };

    private static void KeypadTap(Vector2 p)
    {
        if (Raylib.CheckCollisionPointRec(p, KeypadClose())) { kPressed.Add(KeyboardKey.Escape); return; }
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 3; c++)
            {
                if (!Raylib.CheckCollisionPointRec(p, KeypadKey(r, c))) continue;
                string s = padLabels[r * 3 + c];
                if (s == "<") kPressed.Add(KeyboardKey.Backspace);
                else if (s == "OK") kPressed.Add(KeyboardKey.Enter);
                else chars.Enqueue(s[0]);
                return;
            }
    }

    // ------------------------------------------------------------------ малювання (віртуальні координати)
    private static string Label(Btn b) => b switch
    {
        Btn.Interact => "E",
        Btn.Run => "RUN",
        Btn.Crouch => "SNEAK",
        Btn.Flash => "LIGHT",
        Btn.Use => "USE",
        Btn.Throw => "THROW",
        Btn.Drop => "DROP",
        _ => "II"
    };

    private static void Disc(Vector2 c, float r, bool active, bool latched)
    {
        var fill = active ? new Color(255, 255, 255, 90) : new Color(0, 0, 0, 110);
        var ring = latched ? new Color(255, 215, 90, 230) : new Color(255, 255, 255, 150);
        Raylib.DrawCircle((int)c.X, (int)c.Y, r, fill);
        Raylib.DrawCircleLines((int)c.X, (int)c.Y, r, ring);
        Raylib.DrawCircleLines((int)c.X, (int)c.Y, r - 1f, ring);
    }

    private static void CenteredLabel(string s, Vector2 c, int size)
    {
        s = Loc.T(s);
        int w = Ui.Measure(s, size);
        while (w > 64 && size > 8) { size--; w = Ui.Measure(s, size); }
        Ui.Draw(s, (int)c.X - w / 2, (int)c.Y - size / 2, size, new Color(255, 255, 255, 235));
    }

    /// <summary>Малює елементи керування поверх HUD (режим Play).</summary>
    public static void DrawControls()
    {
        if (!Enabled || Mode != TouchMode.Play) return;
        Layout();

        // джойстик: активний - там, де торкнувся пальцем; неактивний - підказка у куті
        Vector2 so = stickId != int.MinValue ? stickOrigin : new Vector2(135f, VH - 150f);
        Raylib.DrawCircle((int)so.X, (int)so.Y, StickR + 8f, new Color(0, 0, 0, 80));
        Raylib.DrawCircleLines((int)so.X, (int)so.Y, StickR + 8f, new Color(255, 255, 255, 120));
        Vector2 knob = so + stick * StickR;
        Raylib.DrawCircle((int)knob.X, (int)knob.Y, 34f, new Color(255, 255, 255, stickId != int.MinValue ? 120 : 60));

        for (int i = 0; i < (int)Btn.Count; i++)
        {
            if (!BtnActive(i)) continue;
            var b = (Btn)i;
            bool latched = (b == Btn.Run && runLatch) || (b == Btn.Crouch && crouchLatch);
            Disc(bPos[i], bRad[i], bHeld[i] || latched, latched);
            int size = b == Btn.Interact ? 30 : (b == Btn.Pause ? 18 : 14);
            CenteredLabel(Label(b), bPos[i], size);
        }
    }

    /// <summary>Малює цифрову клавіатуру кодового замка (режим Keypad).</summary>
    public static void DrawKeypad(string entry)
    {
        if (!Enabled || Mode != TouchMode.Keypad) return;
        var pn = KeypadPanel();
        Raylib.DrawRectangle(0, 0, (int)VW, (int)VH, new Color(0, 0, 0, 120));
        Raylib.DrawRectangle((int)pn.X, (int)pn.Y, (int)pn.Width, (int)pn.Height, new Color(10, 10, 14, 240));
        Raylib.DrawRectangleLines((int)pn.X, (int)pn.Y, (int)pn.Width, (int)pn.Height, new Color(150, 150, 150, 255));

        string title = Loc.T("CODE LOCK");
        Ui.Draw(title, (int)pn.X + 16, (int)pn.Y + 16, 20, new Color(200, 200, 200, 255));

        var cr = KeypadClose();
        Raylib.DrawRectangleLines((int)cr.X, (int)cr.Y, (int)cr.Width, (int)cr.Height, new Color(200, 100, 90, 255));
        Ui.Draw("X", (int)cr.X + 14, (int)cr.Y + 9, 22, new Color(230, 110, 100, 255));

        string shown = entry.PadRight(4, '_');
        string spaced = string.Join(" ", shown.Select(ch => ch.ToString()));
        int tw = Ui.Measure(spaced, 48);
        Ui.Draw(spaced, (int)(pn.X + pn.Width * 0.5f) - tw / 2, (int)pn.Y + 66, 48, new Color(120, 255, 140, 255));

        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 3; c++)
            {
                var k = KeypadKey(r, c);
                Raylib.DrawRectangle((int)k.X, (int)k.Y, (int)k.Width, (int)k.Height, new Color(40, 40, 48, 255));
                Raylib.DrawRectangleLines((int)k.X, (int)k.Y, (int)k.Width, (int)k.Height, new Color(160, 160, 160, 255));
                string s = padLabels[r * 3 + c];
                int w = Ui.Measure(s, 30);
                Ui.Draw(s, (int)(k.X + k.Width * 0.5f) - w / 2, (int)(k.Y + k.Height * 0.5f) - 14, 30, Color.White);
            }
    }
}
