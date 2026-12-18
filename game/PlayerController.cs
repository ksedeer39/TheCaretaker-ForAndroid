// ============================================================================
//  PlayerController.cs — рух гравця, присідання, біг, гравітація, кроки, шум
//  Raylib-cs 8.x / .NET 8
//  Керування: WASD, мишка, Shift (біг), Ctrl або C (присісти), F (ліхтар)
// ============================================================================
using System.Numerics;
using Raylib_cs;

namespace StealthHorror;

/// <summary>Короткі обгортки для вводу (CBool -> bool).</summary>
/// <summary>
/// Єдина точка вводу. На ПК - клавіатура й миша, на Android - ті самі "віртуальні" клавіші від Touch
/// (джойстик = WASD, кнопки на екрані = E/Q/F/Shift/Ctrl/Esc, ліва/права кнопка миші).
/// </summary>
public static class In
{
    public static bool Down(KeyboardKey k) => Raylib.IsKeyDown(k) || Touch.Down(k);
    public static bool Pressed(KeyboardKey k) => Raylib.IsKeyPressed(k) || Touch.Pressed(k);
    public static bool MouseP(MouseButton b) => Touch.Enabled ? Touch.MousePressed(b) : Raylib.IsMouseButtonPressed(b);
    public static bool MouseD(MouseButton b) => !Touch.Enabled && Raylib.IsMouseButtonDown(b);
    public static Vector2 LookDelta() => Touch.Enabled ? Touch.Look : Raylib.GetMouseDelta();
    public static int CharPressed() { int c = Touch.NextChar(); return c != 0 ? c : Raylib.GetCharPressed(); }
}

public sealed class Player
{
    public const float Radius = 0.3f;
    public const float StandHeight = 1.75f;
    public const float CrouchHeight = 1.15f;
    private const float EyeStand = 1.62f, EyeCrouch = 1.05f;
    private const float WalkSpeed = 2.3f, RunSpeed = 4.1f, CrouchSpeed = 1.15f;
    private const float Gravity = 20f;

    public Vector3 Pos;                 // ноги
    public float Yaw;                   // радіани; вперед = (sin yaw, 0, cos yaw)
    public float Pitch;
    public bool Crouching, Running, Moving, Grounded = true, Flashlight = true;
    public bool Frozen, Climbing, Exhausted;
    public float Stamina = 1f;
    public float Stun;                  // секунд у капкані / оглушення
    public float VelY;
    public float NoiseLevel;            // 0..1 для HUD
    public Furniture? HiddenIn;
    public Item? Held;

    private float eyeH = EyeStand, bobT, stepDist, fallStartY, airT, breakT;
    private Vector3[] climbPts = Array.Empty<Vector3>();
    private float climbT, climbDur = 1f;

    public bool Hidden => HiddenIn != null;
    public float CurHeight => Crouching ? CrouchHeight : StandHeight;

    public Vector3 Forward => new(MathF.Sin(Yaw) * MathF.Cos(Pitch), MathF.Sin(Pitch), MathF.Cos(Yaw) * MathF.Cos(Pitch));
    public Vector3 FlatForward => new(MathF.Sin(Yaw), 0f, MathF.Cos(Yaw));
    public Vector3 Right => new(-MathF.Cos(Yaw), 0f, MathF.Sin(Yaw));

    public Vector3 EyePosition
    {
        get
        {
            if (HiddenIn != null)
            {
                float h = HiddenIn.Type == FurnitureType.Bed ? 0.28f : 1.45f;
                return HiddenIn.Pos + new Vector3(0f, h, 0f);
            }
            float bob = (Moving && Grounded) ? MathF.Sin(bobT) * 0.025f : 0f;
            return Pos + new Vector3(0f, eyeH + bob, 0f);
        }
    }

    /// <summary>Вертикальний FOV. Game підлаштовує його під портретний екран, щоб горизонтальний огляд не був занадто вузьким.</summary>
    public static float Fov = 72f;

    public Camera3D GetCamera()
    {
        Vector3 eye = EyePosition;
        return new Camera3D
        {
            Position = eye,
            Target = eye + Forward,
            Up = Vector3.UnitY,
            FovY = Fov,
            Projection = CameraProjection.Perspective
        };
    }

    public void Respawn(Vector3 pos)
    {
        Pos = pos; Yaw = 0f; Pitch = 0f; VelY = 0f; Grounded = true; Crouching = false; Running = false;
        Stun = 0f; Frozen = false; Climbing = false; HiddenIn = null; Stamina = 1f; Exhausted = false;
        eyeH = EyeStand; stepDist = 0f; airT = 0f; breakT = 0f;
    }

    public void StartClimb(Vector3[] pts, float seconds)
    {
        climbPts = pts; climbT = 0f; climbDur = MathF.Max(0.3f, seconds);
        Climbing = true; Crouching = false; VelY = 0f;
    }

    private static float WrapPi(float a)
    {
        while (a > MathF.PI) a -= MathF.Tau;
        while (a < -MathF.PI) a += MathF.Tau;
        return a;
    }

    public void Update(float dt, World w, bool inputLocked)
    {
        var map = w.Map;
        bool canAct = !inputLocked && !Frozen;

        if (canAct)
        {
            Vector2 md = In.LookDelta();
            Yaw -= md.X * 0.0022f;
            Pitch = Math.Clamp(Pitch - md.Y * 0.0022f, -1.45f, 1.45f);
            if (In.Pressed(KeyboardKey.F)) { Flashlight = !Flashlight; w.Sfx.Play("click", 0.5f); }
        }
        if (Stun > 0f) Stun -= dt;

        // --- сховок: тільки озираємось ---
        if (HiddenIn != null)
        {
            Vector3 fr = HiddenIn.Front;
            float baseYaw = MathF.Atan2(fr.X, fr.Z);
            Yaw = baseYaw + Math.Clamp(WrapPi(Yaw - baseYaw), -0.95f, 0.95f);
            Pitch = Math.Clamp(Pitch, -0.6f, 0.6f);
            Moving = false; Running = false;
            NoiseLevel = Lerp(NoiseLevel, 0f, dt * 4f);
            return;
        }

        // --- драбина / сходи-анімація ---
        if (Climbing)
        {
            climbT += dt / climbDur;
            int segs = climbPts.Length - 1;
            if (climbT >= 1f || segs < 1) { Pos = climbPts[^1]; Climbing = false; Grounded = true; VelY = 0f; }
            else
            {
                float f = climbT * segs;
                int i = Math.Min((int)f, segs - 1);
                Pos = Vector3.Lerp(climbPts[i], climbPts[i + 1], f - i);
            }
            Moving = false;
            return;
        }

        // --- присідання ---
        bool wantCrouch = In.Down(KeyboardKey.LeftControl) || In.Down(KeyboardKey.C);
        if (Crouching && !wantCrouch) { if (!map.Blocked(Pos, Radius, StandHeight)) Crouching = false; }
        else if (!Crouching && wantCrouch) Crouching = true;
        eyeH = Lerp(eyeH, Crouching ? EyeCrouch : EyeStand, MathF.Min(1f, dt * 10f));

        // --- бажаний рух ---
        Vector3 wish = Vector3.Zero;
        if (canAct && Stun <= 0f)
        {
            float f = (In.Down(KeyboardKey.W) ? 1f : 0f) - (In.Down(KeyboardKey.S) ? 1f : 0f);
            float r = (In.Down(KeyboardKey.D) ? 1f : 0f) - (In.Down(KeyboardKey.A) ? 1f : 0f);
            wish = FlatForward * f + Right * r;
            if (wish.LengthSquared() > 0.001f) wish = Vector3.Normalize(wish);
        }
        bool hasWish = wish.LengthSquared() > 0.001f;

        if (Exhausted && Stamina > 0.3f) Exhausted = false;
        Running = hasWish && In.Down(KeyboardKey.LeftShift) && !Crouching && !Exhausted && Stamina > 0.02f && Grounded;
        if (Running)
        {
            Stamina -= dt / 6f;
            if (Stamina <= 0.02f) { Stamina = 0f; Exhausted = true; }
        }
        else Stamina = MathF.Min(1f, Stamina + dt / (hasWish ? 6f : 3.5f));

        float speed = (Crouching ? CrouchSpeed : (Running ? RunSpeed : WalkSpeed)) * Cfg.PlayerSpeed;
        float moved = 0f;
        if (hasWish)
        {
            Vector3 np = map.MoveAndSlide(Pos, wish * speed * dt, Radius, CurHeight);
            moved = new Vector2(np.X - Pos.X, np.Z - Pos.Z).Length();
            Pos = new Vector3(np.X, Pos.Y, np.Z);
        }
        Moving = moved > speed * dt * 0.2f;
        if (Moving && Grounded) bobT += dt * (Running ? 12f : 8f);

        // --- вертикаль: підлога / падіння ---
        float g = map.SurfaceY(Pos, 0.5f);
        if (Grounded)
        {
            if (float.IsNegativeInfinity(g))
            {
                airT += dt;
                if (airT > 0.12f) { Grounded = false; VelY = 0f; fallStartY = Pos.Y; }
            }
            else
            {
                airT = 0f;
                if (Pos.Y - g > 0.45f) { Grounded = false; VelY = 0f; fallStartY = Pos.Y; }
                else Pos = new Vector3(Pos.X, g, Pos.Z);
            }
        }
        if (!Grounded)
        {
            VelY -= Gravity * dt;
            float ny = Pos.Y + VelY * dt;
            float gg = map.SurfaceY(Pos, 0.02f);
            if (!float.IsNegativeInfinity(gg) && ny <= gg)
            {
                Pos = new Vector3(Pos.X, gg, Pos.Z);
                Grounded = true; airT = 0f;
                OnLand(fallStartY - gg, w);
                VelY = 0f;
            }
            else Pos = new Vector3(Pos.X, ny, Pos.Z);
        }
        if (Pos.Y < -30f)
        {
            w.Say("You fell out of the world... she carries you back.");
            Respawn(w.Map.Anchors["PlayerStart"]);
            return;
        }

        // --- гнилі дошки ---
        var under = map.PatchUnder(Pos);
        if (under.HasValue && under.Value.Breakable && Grounded)
        {
            breakT += dt * (Crouching ? 0.4f : 1f);
            if (breakT > 0.5f)
            {
                under.Value.Break();
                w.Sfx.Play("crack", 1f);
                w.Noise.Emit(Pos, 18f, NoiseKind.Loud);
                w.Say("The rotten plank snaps!");
                breakT = 0f;
            }
        }
        else breakT = 0f;

        // --- кроки та шум ---
        stepDist += moved;
        float stride = Crouching ? 2.4f : (Running ? 1.15f : 1.6f);
        if (stepDist >= stride) { stepDist = 0f; DoStep(w, under); }

        float target = Moving ? (Crouching ? 0.15f : (Running ? 1f : 0.45f)) : 0.04f;
        NoiseLevel = Lerp(NoiseLevel, target, MathF.Min(1f, dt * 6f));
    }

    private void DoStep(World w, FloatPatchInfo? under)
    {
        bool creak = under.HasValue && under.Value.Creaky && !Crouching;
        float rad = Crouching ? 1.0f : (Running ? 8f : 4f);
        if (creak) rad = Running ? 16f : 11f;
        float vol = Crouching ? 0.02f : (Running ? 0.22f : 0.10f);
        w.Sfx.Play(creak ? "creak" : "step", creak ? 0.4f : vol, Running ? 1.1f : 0.95f);
        w.Noise.Emit(Pos, rad, NoiseKind.Footstep);
    }

    private void OnLand(float h, World w)
    {
        if (h < 0.6f) return;
        w.Sfx.Play("thud", 0.9f);
        w.Noise.Emit(Pos, 8f + 4f * h, NoiseKind.Loud);
        if (h > 4.5f) { Stun = 2f; w.Say("Ouch! That was a bad fall."); }
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
