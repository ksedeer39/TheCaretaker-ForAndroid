// ============================================================================
//  Program.cs — точка входу: вікно, шейдер (туман + ліхтар), звуки (синтез WAV),
//  головний цикл, 5 днів/спроб, HUD.
// ============================================================================
using System.Numerics;
using Raylib_cs;

namespace StealthHorror;

// ----------------------------------------------------------------------------
//  Звук: усе синтезується в коді, WAV-файли пишуться у тимчасову папку
// ----------------------------------------------------------------------------
public sealed class Sfx
{
    private const int Rate = 22050;
    private readonly Dictionary<string, Sound[]> pool = new();
    private readonly Dictionary<string, int> idx = new();
    public bool Ready;

    public void Load()
    {
        Raylib.InitAudioDevice();
        Ready = Raylib.IsAudioDeviceReady();
        if (!Ready) return;
#if !ANDROID
        string dir = Path.Combine(Path.GetTempPath(), "TheCaretakerSfx_v1");
        Directory.CreateDirectory(dir);
#endif
        foreach (var kv in Synth.All())
        {
#if ANDROID
            // Звуки синтезуються в коді; на Android віддаємо WAV у raylib прямо з пам'яті, без файлів
            Wave wave = Raylib.LoadWaveFromMemory(".wav", ToWav(kv.Value));
            Sound s = Raylib.LoadSoundFromWave(wave);
            Raylib.UnloadWave(wave);
#else
            string path = Path.Combine(dir, kv.Key + ".wav");
            if (!File.Exists(path)) File.WriteAllBytes(path, ToWav(kv.Value));
            Sound s = Raylib.LoadSound(path);
#endif
            int n = (kv.Key == "drone" || kv.Key == "hum") ? 1 : 3;
            var arr = new Sound[n];
            arr[0] = s;
            for (int i = 1; i < n; i++) arr[i] = Raylib.LoadSoundAlias(s);
            pool[kv.Key] = arr;
            idx[kv.Key] = 0;
        }
    }

    public void Unload()
    {
        if (!Ready) return;
        foreach (var arr in pool.Values)
        {
            for (int i = 1; i < arr.Length; i++) Raylib.UnloadSoundAlias(arr[i]);
            Raylib.UnloadSound(arr[0]);
        }
        pool.Clear();
        Raylib.CloseAudioDevice();
        Ready = false;
    }

    public void Play(string name, float vol = 1f, float pitch = 1f)
    {
        if (!Ready || !pool.TryGetValue(name, out var arr)) return;
        int i = idx[name];
        idx[name] = (i + 1) % arr.Length;
        Sound s = arr[i];
        Raylib.SetSoundVolume(s, Math.Clamp(vol, 0f, 1f));
        Raylib.SetSoundPitch(s, pitch);
        Raylib.PlaySound(s);
    }

    public void PlayAt(string name, Vector3 pos, Vector3 listener, float maxDist, float pitch = 1f)
    {
        float d = Vector3.Distance(pos, listener);
        if (d >= maxDist) return;
        float v = 1f - d / maxDist;
        Play(name, v * v, pitch);
    }

    public void LoopIfIdle(string name, float vol)
    {
        if (!Ready || !pool.TryGetValue(name, out var arr)) return;
        bool playing = Raylib.IsSoundPlaying(arr[0]);
        if (playing) return;
        Raylib.SetSoundVolume(arr[0], vol);
        Raylib.PlaySound(arr[0]);
    }

    private static byte[] ToWav(float[] s)
    {
        int n = s.Length;
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(new[] { 'R', 'I', 'F', 'F' });
        bw.Write(36 + n * 2);
        bw.Write(new[] { 'W', 'A', 'V', 'E' });
        bw.Write(new[] { 'f', 'm', 't', ' ' });
        bw.Write(16);
        bw.Write((short)1);
        bw.Write((short)1);
        bw.Write(Rate);
        bw.Write(Rate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write(new[] { 'd', 'a', 't', 'a' });
        bw.Write(n * 2);
        for (int i = 0; i < n; i++) bw.Write((short)(Math.Clamp(s[i], -1f, 1f) * 30000f));
        bw.Flush();
        return ms.ToArray();
    }
}

public static class Synth
{
    private const int Rate = 22050;
    private static readonly Random Rnd = new(1313);
    private static float R() => (float)(Rnd.NextDouble() * 2.0 - 1.0);
    private const float Tau = MathF.PI * 2f;

    private static float[] Make(float sec, Func<float, float> f)
    {
        int n = (int)(sec * Rate);
        var a = new float[n];
        for (int i = 0; i < n; i++) a[i] = f(i / (float)Rate);
        return a;
    }

    public static Dictionary<string, float[]> All()
    {
        var d = new Dictionary<string, float[]>();

        float lp = 0f;
        d["step"] = Make(0.16f, t => { lp += (R() - lp) * 0.10f; return (lp * 2.2f + MathF.Sin(Tau * 70f * t) * 0.5f) * MathF.Exp(-t * 26f) * 0.8f; });

        float ph = 0f;
        d["creak"] = Make(0.8f, t =>
        {
            float fr = 150f + 40f * MathF.Sin(t * 9f) + t * 60f;
            ph += Tau * fr / Rate;
            float saw = (ph / Tau) % 1f * 2f - 1f;
            return MathF.Tanh(saw * 1.8f) * MathF.Min(t * 12f, 1f) * MathF.Exp(-t * 2.2f) * 0.5f;
        });

        float lp2 = 0f;
        d["thud"] = Make(0.4f, t =>
        {
            lp2 += (R() - lp2) * 0.05f;
            return (MathF.Sin(Tau * (62f - 30f * t) * t) * MathF.Exp(-t * 11f) + lp2 * 1.5f * MathF.Exp(-t * 25f)) * 0.9f;
        });

        float ph3 = 0f;
        d["door"] = Make(1.0f, t =>
        {
            float fr = 95f + 30f * MathF.Sin(t * 5f);
            ph3 += Tau * fr / Rate;
            float saw = (ph3 / Tau) % 1f * 2f - 1f;
            float creak = MathF.Tanh(saw * 1.5f) * MathF.Min(t * 8f, 1f) * (t < 0.8f ? 0.35f : 0f);
            float tt = t - 0.82f;
            float thud = tt > 0f ? MathF.Sin(Tau * 58f * tt) * MathF.Exp(-tt * 18f) * 0.8f : 0f;
            return creak + thud;
        });

        float lp4 = 0f;
        d["bang"] = Make(0.5f, t =>
        {
            lp4 += (R() - lp4) * 0.4f;
            return (lp4 * MathF.Exp(-t * 14f) * 0.9f + MathF.Sin(Tau * 110f * t) * MathF.Exp(-t * 10f) * 0.7f) * 0.9f;
        });

        d["snip"] = Make(0.2f, t => { float tt = t % 0.09f; return R() * MathF.Exp(-tt * 140f) * 0.6f; });

        d["piano"] = Make(1.5f, t =>
            (MathF.Sin(Tau * 261.6f * t) + 0.6f * MathF.Sin(Tau * 329.6f * t) + 0.5f * MathF.Sin(Tau * 392f * t)) * MathF.Exp(-t * 2.2f) * 0.25f +
            MathF.Sin(Tau * 523.2f * t) * MathF.Exp(-t * 4f) * 0.1f);

        d["ding"] = Make(1.1f, t =>
            (MathF.Sin(Tau * 1760f * t) * MathF.Exp(-t * 4f) * 0.6f + MathF.Sin(Tau * 2200f * t) * MathF.Exp(-t * 6f) * 0.3f) * 0.6f);

        float ph5 = 0f;
        d["scream"] = Make(1.0f, t =>
        {
            float fr = 880f - 260f * t + 90f * MathF.Sin(t * 47f);
            ph5 += Tau * fr / Rate;
            float s = MathF.Sin(ph5) + 0.5f * MathF.Sin(2f * ph5) + 0.3f * MathF.Sin(3f * ph5);
            return s * MathF.Min(t * 25f, 1f) * MathF.Exp(-t * 1.5f) * 0.3f;
        });

        d["snap"] = Make(0.45f, t =>
            R() * MathF.Exp(-t * 45f) * 0.9f + MathF.Sin(Tau * 1700f * t) * MathF.Exp(-t * 22f) * 0.4f + MathF.Sin(Tau * 90f * t) * MathF.Exp(-t * 14f) * 0.5f);

        float lp6 = 0f;
        d["crack"] = Make(0.4f, t =>
        {
            float n = R(); float hp = n - lp6; lp6 += (n - lp6) * 0.3f;
            return (hp * MathF.Exp(-t * 30f) + MathF.Sin(Tau * 300f * t) * MathF.Exp(-t * 25f) * 0.6f) * 0.8f;
        });

        float lp7 = 0f;
        d["scrape"] = Make(1.0f, t =>
        {
            lp7 += (R() - lp7) * 0.08f;
            return lp7 * 2.5f * (0.5f + 0.5f * MathF.Sin(Tau * 7f * t)) * MathF.Exp(-t * 1.2f) * MathF.Min(t * 8f, 1f) * 0.7f;
        });

        float ph8 = 0f;
        d["hum"] = Make(3.6f, t =>
        {
            float fr = 190f * (1f + 0.03f * MathF.Sin(Tau * 0.9f * t));
            ph8 += Tau * fr / Rate;
            float e = MathF.Pow(MathF.Sin(MathF.PI * t / 3.6f), 2f);
            return (MathF.Sin(ph8) + 0.4f * MathF.Sin(2f * ph8) + 0.2f * MathF.Sin(3f * ph8)) * e * 0.22f;
        });

        d["heart"] = Make(1.0f, t =>
        {
            float a = MathF.Sin(Tau * 52f * t) * MathF.Exp(-t * 16f);
            float tt = t - 0.28f;
            float b = tt > 0f ? MathF.Sin(Tau * 46f * tt) * MathF.Exp(-tt * 18f) * 0.8f : 0f;
            return (a + b) * 0.9f;
        });

        d["drone"] = Make(8.0f, t =>
            (MathF.Sin(Tau * 55f * t) * 0.30f + MathF.Sin(Tau * 55.5f * t) * 0.30f + MathF.Sin(Tau * 82.5f * t) * 0.12f) * 0.5f);

        d["click"] = Make(0.05f, t => R() * MathF.Exp(-t * 200f) * 0.5f);
        d["pickup"] = Make(0.12f, t => MathF.Sin(Tau * 600f * t) * MathF.Exp(-t * 40f) * 0.3f + R() * MathF.Exp(-t * 80f) * 0.2f);

        d["shoot"] = Make(0.4f, t =>
            MathF.Sin(Tau * 220f * t) * MathF.Exp(-t * 14f) * 0.7f + R() * MathF.Exp(-t * 50f) * 0.4f);

        d["buzz"] = Make(0.4f, t => MathF.Sign(MathF.Sin(Tau * 140f * t)) * 0.25f * MathF.Exp(-t * 3f));
        return d;
    }
}

// ----------------------------------------------------------------------------
//  Допоміжне: підміна шейдера в матеріалах моделі
// ----------------------------------------------------------------------------
public static class GfxUtil
{
    public static unsafe void ApplyShader(ref Model m, Shader s)
    {
        for (int i = 0; i < m.MaterialCount; i++) m.Materials[i].Shader = s;
    }
}

public enum GameState { Title, DayIntro, Playing, Paused, Dead, Win }

public static class Program
{
    public static void Main()
    {
        var g = new Game();
        g.Run();
    }
}

// ----------------------------------------------------------------------------
//  Гра
// ----------------------------------------------------------------------------
public sealed class Game
{
    private const string VertexSrc = @"#version 330
in vec3 vertexPosition;
in vec2 vertexTexCoord;
in vec4 vertexColor;
uniform mat4 mvp;
out vec2 fragUV;
out vec4 fragColor;
out float vDepth;
void main()
{
    fragUV = vertexTexCoord;
    fragColor = vertexColor;
    vec4 clip = mvp * vec4(vertexPosition, 1.0);
    vDepth = clip.w;
    gl_Position = clip;
}";

    private const string FragmentSrc = @"#version 330
in vec2 fragUV;
in vec4 fragColor;
in float vDepth;
uniform sampler2D texture0;
uniform vec4 colDiffuse;
uniform vec2 uRes;
uniform float uTanHalf;
uniform float uFlash;
uniform float uFog;
uniform float uTime;
uniform float uAmbient;
uniform float uSelfLit;
out vec4 finalColor;
void main()
{
    vec4 base = texture(texture0, fragUV) * colDiffuse * fragColor;
    vec2 ndc = (gl_FragCoord.xy / uRes) * 2.0 - 1.0;
    float aspect = uRes.x / uRes.y;
    vec2 xy = vec2(ndc.x * aspect * uTanHalf, ndc.y * uTanHalf);
    float cosA = inversesqrt(1.0 + dot(xy, xy));
    float cone = smoothstep(0.90, 0.985, cosA);
    float d = max(vDepth, 0.0);
    float att = 1.0 / (1.0 + 0.10 * d + 0.035 * d * d);
    float flick = 0.94 + 0.06 * sin(uTime * 37.0) * sin(uTime * 11.0);
    float glow = 0.22 / (1.0 + 0.7 * d * d);
    float light = uAmbient + uFlash * flick * (cone * att * 1.7 + 0.15 * att) + glow;
    light = max(light, uSelfLit);
    vec3 col = base.rgb * light;
    float f = clamp(1.0 - exp(-pow(d * uFog, 2.0)), 0.0, 1.0);
    col = mix(col, vec3(0.008, 0.010, 0.014), f);
    finalColor = vec4(col, base.a);
}";

    /// <summary>На Android (OpenGL ES 3.0) потрібен заголовок "#version 300 es" і точність float; решта шейдера та сама.</summary>
    private static string ShaderSrc(string src)
    {
#if ANDROID
        return src.Replace("#version 330", "#version 300 es\nprecision highp float;\nprecision highp int;");
#else
        return src;
#endif
    }

    private World w = null!;
    private readonly Sfx sfx = new();
    private GameState state = GameState.Title;
    private float stateT, heartT, danger;
    private bool debug;
    private string assetsDir = "assets";
    private bool assetsOk;

    private Shader shader;
    private int locRes, locTan, locFlash, locFog, locTime, locAmb, locSelf;

    private readonly Dictionary<string, Model?> modelCache = new();
    private readonly Dictionary<string, Model?> parts = new();
    private Model? caretakerModel;
    private bool worldBuilt;

    // ------------------------------------------------------------------ запуск
    public void Run()
    {
#if ANDROID
        Touch.Enabled = true;
        Raylib.SetConfigFlags(ConfigFlags.VSyncHint);
#else
        Touch.Enabled = Environment.GetEnvironmentVariable("CARETAKER_TOUCH") == "1";   // перевірка сенсорного UI на ПК
        Raylib.SetConfigFlags(ConfigFlags.Msaa4xHint | ConfigFlags.VSyncHint);
#endif
        Cfg.Load();
#if ANDROID
        Raylib.InitWindow(0, 0, "The Caretaker");   // 0x0 = на весь екран пристрою
#else
        Raylib.InitWindow(1280, 720, "The Caretaker");
        Raylib.ToggleBorderlessWindowed();          // одразу на весь екран (F11 - перемикач)
#endif
        Raylib.SetExitKey(KeyboardKey.Null);
        Raylib.SetTargetFPS(Touch.Enabled ? 60 : 144);
        Rlgl.SetClipPlanes(0.05, 120.0);

        sfx.Load();
        HouseTextures.Load(256);
        shader = Raylib.LoadShaderFromMemory(ShaderSrc(VertexSrc), ShaderSrc(FragmentSrc));
        locRes = Raylib.GetShaderLocation(shader, "uRes");
        locTan = Raylib.GetShaderLocation(shader, "uTanHalf");
        locFlash = Raylib.GetShaderLocation(shader, "uFlash");
        locFog = Raylib.GetShaderLocation(shader, "uFog");
        locTime = Raylib.GetShaderLocation(shader, "uTime");
        locAmb = Raylib.GetShaderLocation(shader, "uAmbient");
        locSelf = Raylib.GetShaderLocation(shader, "uSelfLit");

        assetsDir = FindAssets();
        assetsOk = AssetPaths.Resolve("caretaker.glb") != null;
        Ui.Load(assetsDir);
        Diag.Log($"shader uniform locations: texture0={Raylib.GetShaderLocation(shader, "texture0")} colDiffuse={Raylib.GetShaderLocation(shader, "colDiffuse")} mvp={Raylib.GetShaderLocation(shader, "mvp")}");
        caretakerModel = LoadModelSafe("caretaker.glb");
        foreach (var n in new[] { "wardrobe_door_l", "wardrobe_door_r", "chest_lid", "safe_door",
                                  "frontdoor_lock_boards", "frontdoor_lock_padlock", "frontdoor_lock_code",
                                  "frontdoor_lock_wires", "frontdoor_lock_keyhole" })
            parts[n] = LoadModelSafe(n + ".glb");
        Diag.Flush();

        while (true)
        {
            bool close = Raylib.WindowShouldClose();
            if (close) break;
            float dt = MathF.Min(Raylib.GetFrameTime(), 0.05f);
            Update(dt);
            Draw();
        }

        if (worldBuilt) w.Map.UnloadModels();
        sfx.Unload();
        HouseTextures.Unload();
        Ui.Unload();
        Raylib.CloseWindow();
    }

    private static string FindAssets()
    {
        string[] cands =
        {
            Path.Combine(Directory.GetCurrentDirectory(), "assets"),
            Path.Combine(AppContext.BaseDirectory, "assets"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "assets"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "assets"),
        };
        foreach (var c in cands) if (Directory.Exists(c)) return c;
        return "assets";
    }

    private Model? LoadModelSafe(string file)
    {
        if (modelCache.TryGetValue(file, out var cached)) return cached;
        string? path = AssetPaths.Resolve(file);      // на Android - ім'я файлу всередині APK
        if (path == null)
        {
            string alt = Path.Combine(assetsDir, file);
            if (File.Exists(alt)) path = alt;
        }
        Model? res = null;
        if (path != null)
        {
            Model m = Raylib.LoadModel(path);
            Diag.LogModel(file, path, m);
            GfxUtil.ApplyShader(ref m, shader);
            res = m;
        }
        else Diag.Log("MISSING: " + file);
        modelCache[file] = res;
        return res;
    }

    // ------------------------------------------------------------------ нова гра / день
    private void NewGame()
    {
        if (worldBuilt) w.Map.UnloadModels();
        w = new World { Sfx = sfx };
        w.Map = HouseMap.Build();
        w.Map.LoadModels(assetsDir);
        foreach (var f in w.Map.Furnitures)
        {
            if (!f.Model.HasValue) continue;
            Model m = f.Model.Value;
            GfxUtil.ApplyShader(ref m, shader);
            f.Model = m;
        }
        w.Player = new Player();
        w.Player.Respawn(w.Map.Anchors["PlayerStart"]);
        w.Enemy = new Caretaker(w);
        w.Enemy.Reset(w.Map.Anchors["CaretakerStart"]);
        w.Puz = new Puzzles();
        w.Puz.Init(w);
        w.Inter = new Interactor(w);
        ItemFactory.Loader = LoadModelSafe;
        ItemFactory.SpawnAll(w, LoadModelSafe);
        worldBuilt = true;
        Diag.Flush();
        w.Say(Cfg.NoEnemy ? "Practice mode: nobody is home. Five locks hold the front door." : "Find a way out. Five locks hold the front door.", 6f);
    }

    private void ResetDay()
    {
        w.Player.Respawn(w.Map.Anchors["PlayerStart"]);
        w.Enemy.Reset(w.Map.Anchors["CaretakerStart"]);
        w.Traps.Clear();
        w.Noise.Pending.Clear();
        w.CaughtPending = false;
        w.Say($"Day {w.Day}. She is listening...", 5f);
    }

    private void HandleCaught()
    {
        var p = w.Player;
        w.CaughtPending = false;
        if (p.Held != null)
        {
            var it = p.Held;
            it.Held = false; it.Flying = true; it.LandNoise = 0.2f;
            it.Pos = p.Pos + new Vector3(0f, 0.5f, 0f);
            it.Vel = Vector3.Zero;
            p.Held = null;
        }
        p.HiddenIn = null;
        w.Sfx.Play("scream", 1f, 0.6f);
        w.Day++;
        stateT = 0f;
        state = w.Day > Cfg.MaxDays ? GameState.Dead : GameState.DayIntro;
    }

    // ------------------------------------------------------------------ оновлення
    private static void LockCursor(bool locked)
    {
        if (Touch.Enabled) return;            // на телефоні курсора немає
        if (locked) Raylib.DisableCursor(); else Raylib.EnableCursor();
    }

    // ------------------------------------------------------------------ масштаб інтерфейсу (Android: портрет / ландшафт)
    private float uiS = 1f;
    private int vW = 1280, vH = 720;
    private static int uiW = 1280;

    /// <summary>
    /// "Віртуальний" екран інтерфейсу. На ПК = реальний розмір. На телефоні: ландшафт - висота 720, портрет - ширина 720;
    /// увесь 2D-інтерфейс малюється в цих одиницях і масштабується Camera2D, тож жоден елемент не вилазить за екран.
    /// </summary>
    private void ComputeUi()
    {
        int pw = Raylib.GetScreenWidth(), ph = Raylib.GetScreenHeight();
        uiS = 1f;
        if (Touch.Enabled && pw > 0 && ph > 0) uiS = ph > pw ? pw / 720f : ph / 720f;
        vW = (int)(pw / uiS); vH = (int)(ph / uiS); uiW = vW;
        Touch.Scale = uiS; Touch.VW = vW; Touch.VH = vH;

        // у портреті вертикальний FOV збільшується, щоб горизонтальний огляд не був надто вузьким
        float aspect = ph > 0 ? (float)pw / ph : 1.78f;
        Player.Fov = aspect >= 1f
            ? (aspect > 1.8f ? 66f : 72f)
            : MathF.Min(100f, 2f * MathF.Atan(MathF.Tan(42.5f * MathF.PI / 180f) / aspect) * 180f / MathF.PI);
    }

    private void BeginUi() { if (uiS != 1f) Raylib.BeginMode2D(new Camera2D { Zoom = uiS }); }
    private void EndUi() { if (uiS != 1f) Raylib.EndMode2D(); }

    private void Update(float dt)
    {
        ComputeUi();
        Touch.Mode = (state == GameState.Playing && worldBuilt)
            ? (w.Inter.KeypadOpen ? TouchMode.Keypad : TouchMode.Play)
            : TouchMode.Menu;
        Touch.HasItem = worldBuilt && w.Player.Held != null;
        Touch.Update(Raylib.GetScreenWidth(), Raylib.GetScreenHeight());

        switch (state)
        {
            case GameState.Title:
                UpdateMenu();
                break;

            case GameState.DayIntro:
                stateT += dt;
                if (stateT > 3.4f)
                {
                    if (w.Day > 1 || w.Player.Frozen) ResetDay();
                    state = GameState.Playing;
                    LockCursor(true);
                }
                break;

            case GameState.Playing:
                UpdatePlaying(dt);
                break;

            case GameState.Paused:
                if (In.Pressed(KeyboardKey.Escape) || In.Pressed(KeyboardKey.Enter) || Touch.TapPressed)
                { state = GameState.Playing; LockCursor(true); }
                break;

            case GameState.Dead:
            case GameState.Win:
                LockCursor(false);
                if (In.Pressed(KeyboardKey.Enter) || Touch.TapPressed) state = GameState.Title;
                break;
        }
        if (!Touch.Enabled && In.Pressed(KeyboardKey.F11)) Raylib.ToggleBorderlessWindowed();
        if (In.Pressed(KeyboardKey.F1)) debug = !debug;
    }

    private void UpdatePlaying(float dt)
    {
        if (In.Pressed(KeyboardKey.Escape) && !w.Inter.KeypadOpen)
        {
            state = GameState.Paused;
            LockCursor(false);
            return;
        }

        w.Time += dt;
        if (w.MessageTime > 0f) w.MessageTime -= dt;

        w.Player.Update(dt, w, w.Inter.KeypadOpen);
        w.Inter.Update(dt);
        ItemPhysics.Update(w, dt);
        w.Enemy.Update(dt);   // у практиці сторожиха вимкнена всередині Update
        w.Puz.Update(w, dt);
        sfx.LoopIfIdle("drone", 0.22f);

        var p = w.Player;
        var e = w.Enemy;

        // небезпека поруч -> серцебиття
        float dist = Geo.Flat(e.Pos, p.Pos);
        danger = (!Cfg.NoEnemy && MathF.Abs(e.Pos.Y - p.Pos.Y) < 2.5f) ? Math.Clamp(1f - dist / 11f, 0f, 1f) : 0f;
        if (e.State == EnemyState.Stunned) danger = 0f;
        heartT -= dt;
        if (danger > 0.12f && heartT <= 0f)
        {
            sfx.Play("heart", 0.35f + 0.65f * danger);
            heartT = 1.25f - 0.7f * danger;
        }

        if (w.Puz.FrontOpened && Geo.Inside(w.Map.ExitZone, p.Pos))
        {
            state = GameState.Win; stateT = 0f;
            return;
        }
        if (w.CaughtPending) HandleCaught();
    }

    // ------------------------------------------------------------------ малювання
    private void Draw()
    {
        Raylib.BeginDrawing();
        Raylib.ClearBackground(new Color(0, 0, 0, 255));
        ComputeUi();
        int W = vW, H = vH;

        switch (state)
        {
            case GameState.Title: BeginUi(); DrawTitle(W, H); EndUi(); break;
            case GameState.DayIntro: BeginUi(); DrawIntro(W, H); EndUi(); break;
            default:
                DrawScene();
                BeginUi();
                DrawHud(W, H);
                Touch.DrawControls();
                Touch.DrawKeypad(w.Inter.Entry);
                if (state == GameState.Paused) DrawPause(W, H);
                if (state == GameState.Win) DrawEnd(W, H, "YOU ESCAPED!", $"Free on day {w.Day} of 5.", new Color(120, 255, 140, 255));
                if (state == GameState.Dead) DrawEnd(W, H, "YOU NEVER LEFT", "Five days. Five times she found you.", new Color(255, 70, 70, 255));
                EndUi();
                break;
        }
        Raylib.EndDrawing();
    }

    private static void Txt(string s, int x, int y, int size, Color c)
    {
        Ui.Draw(s, x + 2, y + 2, size, new Color(0, 0, 0, 200));
        Ui.Draw(s, x, y, size, c);
    }

    private static void TxtC(string s, int cx, int y, int size, Color c)
    {
        // довгі рядки (особливо українські) автоматично зменшуються, щоб влізти в екран
        int maxW = uiW - 40;
        int tw = Ui.Measure(s, size);
        while (tw > maxW && size > 8) { size--; tw = Ui.Measure(s, size); }
        Txt(s, cx - tw / 2, y, size, c);
    }

    // ------------------------------------------------------------------ меню
    private int menuSel;

    private static int RowPitch => Touch.Enabled ? 70 : 46;

    private static Rectangle MenuRow(int i, int W, int H) =>
        new Rectangle(W / 2 - 300, (int)(H * 0.58f) + i * RowPitch, 600, Touch.Enabled ? 58 : 38);

    private void MenuAct(int act, bool confirm)
    {
        switch (menuSel)
        {
            case 0:
                if (confirm) { NewGame(); state = GameState.DayIntro; stateT = 0f; }
                break;
            case 1: Cfg.CycleDifficulty(act); sfx.Play("click", 0.5f); break;
            case 2: Cfg.ToggleLanguage(); sfx.Play("click", 0.5f); break;
        }
    }

    private void UpdateMenu()
    {
        int W = vW, H = vH;
        if (Touch.Enabled)
        {
            // тап по рядку: вибрати й виконати (складність / мова перемикаються по колу)
            if (Touch.TapPressed)
                for (int i = 0; i < 3; i++)
                    if (Raylib.CheckCollisionPointRec(Touch.TapPos, MenuRow(i, W, H))) { menuSel = i; MenuAct(1, true); }
            return;
        }
        if (In.Pressed(KeyboardKey.Down) || In.Pressed(KeyboardKey.S)) menuSel = (menuSel + 1) % 3;
        if (In.Pressed(KeyboardKey.Up) || In.Pressed(KeyboardKey.W)) menuSel = (menuSel + 2) % 3;

        Vector2 mp = Raylib.GetMousePosition();
        Vector2 md = Raylib.GetMouseDelta();
        int over = -1;
        for (int i = 0; i < 3; i++)
            if (Raylib.CheckCollisionPointRec(mp, MenuRow(i, W, H))) over = i;
        if (over >= 0 && (md.X != 0f || md.Y != 0f)) menuSel = over;

        int act = 0;   // 0 - нічого, 1 - вперед/активувати, -1 - назад
        if (In.Pressed(KeyboardKey.Enter) || In.Pressed(KeyboardKey.Space)) act = 1;
        if (In.Pressed(KeyboardKey.Right) || In.Pressed(KeyboardKey.D)) act = 1;
        if (In.Pressed(KeyboardKey.Left) || In.Pressed(KeyboardKey.A)) act = -1;
        if (over >= 0)
        {
            if (In.MouseP(MouseButton.Left)) { menuSel = over; act = 1; }
            if (In.MouseP(MouseButton.Right)) { menuSel = over; act = -1; }
        }
        if (act == 0) return;

        bool isEnterOrClick = In.Pressed(KeyboardKey.Enter) || In.Pressed(KeyboardKey.Space) || In.MouseP(MouseButton.Left);
        MenuAct(act, isEnterOrClick);
    }

    private void DrawTitle(int W, int H)
    {
        TxtC("THE CARETAKER", W / 2, H / 12, 64, new Color(210, 60, 50, 255));
        TxtC("She cannot see. She hears everything.", W / 2, H / 12 + 80, 24, new Color(200, 200, 190, 255));
        string[] lines = Touch.Enabled ? new[]
        {
            "Left stick - move     Drag right side - look",
            "E - interact / pick up / hide / hold to unscrew",
            "RUN is loud, SNEAK is quiet. Tap them to toggle.",
            "LIGHT - flashlight     USE / THROW / DROP - item in hand",
            "",
            "Break five locks on the front door, open it and run outside.",
            Cfg.NoEnemy ? "Practice: she is not here. You have all the time you need."
                        : "You have five days. Each time she catches you, a new day begins.",
        } : new[]
        {
            "WASD - move      Mouse - look      Shift - run (loud!)      Ctrl / C - crouch (quiet)",
            "E - interact / pick up / hide      G or Right mouse - throw      Q - drop      Left mouse - use item",
            "F - flashlight      Esc - pause      F1 - debug      F11 - fullscreen",
            "",
            "Break five locks on the front door, open it and run outside.",
            Cfg.NoEnemy ? "Practice: she is not here. You have all the time you need."
                        : "You have five days. Each time she catches you, a new day begins.",
        };
        for (int i = 0; i < lines.Length; i++) TxtC(lines[i], W / 2, H / 12 + 140 + i * 28, 20, new Color(190, 190, 180, 255));

        // кнопки меню
        string[] rows =
        {
            Loc.T("START GAME"),
            Loc.T("Difficulty") + ":  < " + Loc.T(Cfg.DiffName(Cfg.Diff)) + " >",
            "Language / Мова:  < " + (Cfg.Ua ? "Українська" : "English") + " >",
        };
        for (int i = 0; i < 3; i++)
        {
            var r = MenuRow(i, W, H);
            bool sel = i == menuSel;
            Raylib.DrawRectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height, sel ? new Color(70, 14, 14, 230) : new Color(0, 0, 0, 150));
            Raylib.DrawRectangleLines((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height, sel ? new Color(230, 80, 60, 255) : new Color(110, 110, 110, 255));
            TxtC(rows[i], W / 2, (int)(r.Y + r.Height / 2 - 11), 22, sel ? new Color(255, 230, 140, 255) : new Color(210, 210, 200, 255));
        }
        TxtC(Cfg.DiffDesc(Cfg.Diff), W / 2, (int)(H * 0.58f) + 3 * RowPitch + 12, 18, new Color(180, 200, 170, 255));

        if (!assetsOk)
        {
            TxtC("assets folder not found - run Start_Generate_Assets.bat first (placeholder shapes will be used).",
                 W / 2, H - 100, 18, new Color(255, 190, 60, 255));
            TxtC("Looked in: " + AssetPaths.Describe(), W / 2, H - 72, 14, new Color(200, 160, 60, 255));
        }
        TxtC(Touch.Enabled ? "Tap a row to select / change" : "W/S or Up/Down - select      A/D or Left/Right - change      Enter - confirm",
             W / 2, H - 40, 16, new Color(150, 150, 150, 255));
    }

    private void DrawIntro(int W, int H)
    {
        float a = stateT < 0.8f ? stateT / 0.8f : (stateT > 2.6f ? Math.Max(0f, (3.4f - stateT) / 0.8f) : 1f);
        byte al = (byte)(Math.Clamp(a, 0f, 1f) * 255f);
        string s = Cfg.NoEnemy ? "Practice" : $"Day {w.Day}";
        int tw = Ui.Measure(s, 96);
        Ui.Draw(s, W / 2 - tw / 2, H / 2 - 70, 96, new Color((byte)220, (byte)60, (byte)50, (byte)al));
        string sub = Cfg.NoEnemy ? "Nobody is home. Explore in peace."
                   : (w.Day == 1 ? "Find a way out." : (w.Day == Cfg.MaxDays ? "The last chance." : "She listens harder."));
        int tw2 = Ui.Measure(sub, 26);
        Ui.Draw(sub, W / 2 - tw2 / 2, H / 2 + 50, 26, new Color((byte)200, (byte)200, (byte)190, (byte)al));
    }

    private void DrawPause(int W, int H)
    {
        Raylib.DrawRectangle(0, 0, W, H, new Color(0, 0, 0, 170));
        TxtC("PAUSED", W / 2, H / 2 - 40, 60, Color.White);
        TxtC(Touch.Enabled ? "Tap to resume" : "Esc or Enter - resume", W / 2, H / 2 + 30, 24, new Color(200, 200, 200, 255));
    }

    private void DrawEnd(int W, int H, string title, string sub, Color c)
    {
        Raylib.DrawRectangle(0, 0, W, H, new Color(0, 0, 0, 190));
        TxtC(title, W / 2, H / 2 - 80, 72, c);
        TxtC(sub, W / 2, H / 2 + 10, 28, new Color(220, 220, 210, 255));
        TxtC(Touch.Enabled ? "Tap for the title screen" : "Press ENTER for the title screen", W / 2, H / 2 + 80, 24, new Color(200, 200, 200, 255));
    }

    // ------------------------------------------------------------------ 3D-сцена
    private void SetF(int loc, float v) => Raylib.SetShaderValue(shader, loc, v, ShaderUniformDataType.Float);

    private void DrawScene()
    {
        var p = w.Player;
        Camera3D cam = p.GetCamera();

        SetF(locTan, MathF.Tan(cam.FovY * 0.5f * MathF.PI / 180f));
        Raylib.SetShaderValue(shader, locRes, new Vector2(Raylib.GetRenderWidth(), Raylib.GetRenderHeight()), ShaderUniformDataType.Vec2);
        SetF(locFlash, p.Flashlight ? 1f : 0f);
        SetF(locFog, 0.065f);
        SetF(locTime, (float)Raylib.GetTime());
        SetF(locAmb, 0.05f);
        SetF(locSelf, 0f);

        Raylib.BeginMode3D(cam);
        Raylib.BeginShaderMode(shader);
        w.Map.Draw(cam.Position, 26f);
        DrawProps();
        DrawItems();
        DrawTraps();
        if (!Cfg.NoEnemy) DrawEnemy();
        Raylib.EndShaderMode();
        DrawHeldItem(cam);
        Raylib.EndMode3D();
    }

    private void DrawPart(string name, Vector3 pos, float yaw, Vector3 hinge, Vector3 axis, float angle)
    {
        if (!parts.TryGetValue(name, out var m) || !m.HasValue) return;
        Rlgl.PushMatrix();
        Rlgl.Translatef(pos.X, pos.Y, pos.Z);
        Rlgl.Rotatef(yaw, 0f, 1f, 0f);
        Rlgl.Translatef(hinge.X, hinge.Y, hinge.Z);
        Rlgl.Rotatef(angle, axis.X, axis.Y, axis.Z);
        Raylib.DrawModel(m.Value, Vector3.Zero, 1f, Color.White);
        Rlgl.PopMatrix();
    }

    private void DrawProps()
    {
        foreach (var f in w.Map.Furnitures)
        {
            if (!f.Model.HasValue) continue;
            float open = w.Puz.PartOpen(f.Id);
            switch (f.Type)
            {
                case FurnitureType.Wardrobe:
                case FurnitureType.WardrobeSecret:
                    DrawPart("wardrobe_door_l", f.Pos, f.RotY, new Vector3(0.6f, 0f, 0.275f), Vector3.UnitY, 105f * open);
                    DrawPart("wardrobe_door_r", f.Pos, f.RotY, new Vector3(-0.6f, 0f, 0.275f), Vector3.UnitY, -105f * open);
                    break;
                case FurnitureType.Chest:
                    DrawPart("chest_lid", f.Pos, f.RotY, new Vector3(0f, 0.42f, -0.25f), Vector3.UnitX, -100f * open);
                    break;
                case FurnitureType.Safe:
                    DrawPart("safe_door", f.Pos, f.RotY, new Vector3(-0.27f, 0f, 0.25f), Vector3.UnitY, -110f * open);
                    break;
            }
        }

        // п'ять замків на вхідних дверях
        var pz = w.Puz;
        var a = w.Map.Anchors;
        const float lz = 0.09f;
        if (!pz.BoardsRemoved) DrawPart("frontdoor_lock_boards", new Vector3(a["Lock_Boards"].X, a["Lock_Boards"].Y, lz), 0f, Vector3.Zero, Vector3.UnitY, 0f);
        if (!pz.PadlockOff) DrawPart("frontdoor_lock_padlock", new Vector3(a["Lock_Padlock"].X, a["Lock_Padlock"].Y, lz), 0f, Vector3.Zero, Vector3.UnitY, 0f);
        DrawPart("frontdoor_lock_code", new Vector3(a["Lock_Code"].X, a["Lock_Code"].Y, lz), 0f, Vector3.Zero, Vector3.UnitY, 0f);
        if (pz.WiresCut < 3) DrawPart("frontdoor_lock_wires", new Vector3(a["Lock_Wires"].X, a["Lock_Wires"].Y, lz), 0f, Vector3.Zero, Vector3.UnitY, 0f);
        if (!pz.KeyUnlocked) DrawPart("frontdoor_lock_keyhole", new Vector3(a["Lock_Keyhole"].X, a["Lock_Keyhole"].Y, lz), 0f, Vector3.Zero, Vector3.UnitY, 0f);
    }

    private void DrawItemAt(Item it, Vector3 pos, float yawDeg, bool held)
    {
        Rlgl.PushMatrix();
        Rlgl.Translatef(pos.X, pos.Y, pos.Z);
        Rlgl.Rotatef(yawDeg, 0f, 1f, 0f);
        if (it.Lying) Rlgl.Rotatef(held ? 65f : 90f, 1f, 0f, 0f);
        float sc = ItemScale(it.Id);
        if (sc != 1f) Rlgl.Scalef(sc, sc, sc);      // дрібні інструменти трохи збільшені, щоб їх було видно
        if (it.Model.HasValue)
            Raylib.DrawModel(it.Model.Value, Vector3.Zero, 1f, Color.White);
        else if (it.Id == "Crossbow")
        {
            Raylib.DrawCubeV(new Vector3(0f, 0.05f, 0.2f), new Vector3(0.08f, 0.08f, 0.7f), new Color(90, 60, 40, 255));
            Raylib.DrawCubeV(new Vector3(0f, 0.05f, 0.5f), new Vector3(0.6f, 0.04f, 0.06f), new Color(50, 35, 25, 255));
        }
        else
            Raylib.DrawCubeV(new Vector3(0f, it.FallbackSize.Y * 0.5f, 0f), it.FallbackSize, it.Fallback);
        Rlgl.PopMatrix();
    }

    private static float ItemScale(string id) => id switch
    {
        "Hammer" => 1.7f, "CuttingPliers" => 1.7f, "Screwdriver" => 1.7f,
        "MasterKey" => 2.2f, "SafeKey" => 2.2f, "ShedKey" => 2.2f,
        "Cogwheels" => 1.4f, "Teddy" => 1.25f, _ => 1f
    };

    private void DrawItems()
    {
        // предмети, які можна підняти, ледь світяться, щоб у темряві було видно їхні текстури
        Rlgl.DrawRenderBatchActive();
        SetF(locSelf, 0.28f);
        foreach (var it in w.Items)
        {
            if (it.Held) continue;
            Vector3 pos = it.Pos + (it.Lying ? new Vector3(0f, 0.02f, 0f) : Vector3.Zero);
            float yaw = it.Flying ? it.Spin : (it.Id.Length * 37f);
            DrawItemAt(it, pos, yaw, false);
        }
        Rlgl.DrawRenderBatchActive();
        SetF(locSelf, 0f);
    }

    private void DrawHeldItem(Camera3D cam)
    {
        var p = w.Player;
        var it = p.Held;
        if (it == null || p.Hidden) return;
        Vector3 pos = cam.Position + p.Forward * 0.55f + p.Right * 0.26f + new Vector3(0f, -0.3f, 0f);
        Rlgl.DrawRenderBatchActive();
        Rlgl.DisableDepthTest();
        SetF(locSelf, 0.6f);
        Raylib.BeginShaderMode(shader);
        DrawItemAt(it, pos, p.Yaw * 180f / MathF.PI, true);
        Raylib.EndShaderMode();
        Rlgl.DrawRenderBatchActive();
        SetF(locSelf, 0f);
        Rlgl.EnableDepthTest();
    }

    private void DrawTraps()
    {
        Model? tm = LoadModelSafe("bear_trap.glb");
        foreach (var t in w.Traps)
        {
            Color tint = t.Armed ? Color.White : new Color(120, 60, 60, 255);
            if (tm.HasValue) Raylib.DrawModel(tm.Value, t.Pos + new Vector3(0f, 0.01f, 0f), 1f, tint);
            else Raylib.DrawCylinder(t.Pos, 0.25f, 0.25f, 0.05f, 12, t.Armed ? new Color(110, 80, 60, 255) : new Color(120, 60, 60, 255));
        }
    }

    private void DrawEnemy()
    {
        var e = w.Enemy;
        float bob = e.Moving ? MathF.Sin(e.AnimT * (e.Running ? 14f : 7f)) * 0.03f : 0f;
        float lean = e.Running ? 12f : 3f;
        float drop = 0f;
        if (e.State == EnemyState.Attack) lean = 25f * MathF.Sin(MathF.Min(e.AttackT / 0.55f, 1f) * MathF.PI);
        if (e.State == EnemyState.Stunned) { lean = 70f; drop = -0.25f; }

        Rlgl.PushMatrix();
        Rlgl.Translatef(e.Pos.X, e.Pos.Y + bob + drop, e.Pos.Z);
        Rlgl.Rotatef(e.Yaw, 0f, 1f, 0f);
        Rlgl.Rotatef(lean, 1f, 0f, 0f);
        if (caretakerModel.HasValue)
            Raylib.DrawModel(caretakerModel.Value, Vector3.Zero, 1f, Color.White);
        else
        {
            Raylib.DrawCylinder(new Vector3(0f, 0f, 0f), 0.22f, 0.38f, 1.2f, 10, new Color(200, 195, 175, 255));
            Raylib.DrawSphere(new Vector3(0f, 1.6f, -0.1f), 0.18f, new Color(170, 140, 120, 255));
            Raylib.DrawCubeV(new Vector3(-0.25f, 1.0f, 0.2f), new Vector3(0.06f, 0.06f, 0.7f), new Color(110, 80, 50, 255));
        }
        Rlgl.PopMatrix();
    }

    // ------------------------------------------------------------------ HUD
    private void DrawHud(int W, int H)
    {
        var p = w.Player;
        var pz = w.Puz;

        if (danger > 0.05f)
            Raylib.DrawRectangle(0, 0, W, H, new Color((byte)130, (byte)0, (byte)0, (byte)(Math.Clamp(danger, 0f, 1f) * 70f)));

        if (p.Hidden)
        {
            Raylib.DrawRectangle(0, 0, W, H, new Color(0, 0, 0, 90));
            TxtC("Hidden - stay quiet", W / 2, 60, 24, new Color(200, 200, 200, 255));
        }
        if (p.Stun > 0f)
            TxtC(p.Stun > 0.1f ? "You are stuck!" : "", W / 2, H / 2 - 80, 36, new Color(255, 90, 60, 255));

        Raylib.DrawCircle(W / 2, H / 2, 2.5f, new Color(255, 255, 255, 170));

        var inter = w.Inter;
        float promptY = Touch.Enabled ? 0.56f : 0.62f;
        if (inter.Prompt.Length > 0 && !(Touch.Enabled && inter.KeypadOpen)) TxtC(inter.Prompt, W / 2, (int)(H * promptY), 24, Color.White);
        if (inter.HoldProgress > 0f)
        {
            int bw = 240, bx = W / 2 - bw / 2, by = (int)(H * promptY) + 36;
            Raylib.DrawRectangle(bx, by, bw, 12, new Color(0, 0, 0, 180));
            Raylib.DrawRectangle(bx, by, (int)(bw * Math.Clamp(inter.HoldProgress, 0f, 1f)), 12, new Color(230, 200, 60, 255));
        }
        if (w.MessageTime > 0f && w.Message.Length > 0)
        {
            byte al = (byte)(Math.Clamp(w.MessageTime, 0f, 1f) * 255f);
            TxtC(w.Message, W / 2, (int)(H * (Touch.Enabled ? 0.68f : 0.78f)), 22, new Color((byte)255, (byte)235, (byte)160, (byte)al));
        }

        // верхній лівий кут: замки та нотатки
        Txt($"Front door locks open: {5 - pz.LocksLeft}/5", 16, 14, 20, new Color(220, 220, 210, 255));
        int ny = 42;
        if (Touch.Enabled)
        {
            // на телефоні нижні кути зайняті джойстиком і кнопками - статус переносимо вгору ліворуч
            string hsT = p.Held != null ? "In hand: " + p.Held.Name + (p.Held.Id == "Crossbow" ? $" ({p.Held.Charges} bolts)" : "") : "Hands empty";
            Txt(hsT, 16, 40, 18, Color.White);
            Raylib.DrawRectangle(16, 70, 130, 8, new Color(0, 0, 0, 150));
            Raylib.DrawRectangle(16, 70, (int)(130 * Math.Clamp(p.Stamina, 0f, 1f)), 8,
                p.Exhausted ? new Color(200, 70, 60, 255) : new Color(120, 200, 120, 255));
            Txt("Noise", 160, 66, 14, new Color(200, 200, 200, 255));
            Raylib.DrawRectangle(224, 68, 110, 10, new Color(0, 0, 0, 150));
            Color ncT = p.NoiseLevel > 0.7f ? new Color(230, 70, 60, 255) : (p.NoiseLevel > 0.3f ? new Color(230, 190, 60, 255) : new Color(110, 190, 110, 255));
            Raylib.DrawRectangle(224, 68, (int)(110 * Math.Clamp(p.NoiseLevel, 0f, 1f)), 10, ncT);
            ny = 92;
        }
        foreach (var n in w.Notes) { Txt(n, 16, ny, 18, new Color(190, 210, 160, 255)); ny += 24; }

        // верхній правий кут: день
        string ds = Cfg.NoEnemy ? "Practice" : $"Day {Math.Min(w.Day, Cfg.MaxDays)} / {Cfg.MaxDays}";
        Txt(ds, W - Ui.Measure(ds, 26) - 16, 14, 26, new Color(230, 90, 70, 255));

        // знизу: в руці, витривалість, шум (на ПК)
        if (!Touch.Enabled) DrawHudBottom(W, H);

        // кодова клавіатура (на телефоні її малює Touch.DrawKeypad)
        if (inter.KeypadOpen && !Touch.Enabled)
        {
            Raylib.DrawRectangle(W / 2 - 170, H / 2 - 90, 340, 160, new Color(10, 10, 14, 235));
            Raylib.DrawRectangleLines(W / 2 - 170, H / 2 - 90, 340, 160, new Color(150, 150, 150, 255));
            TxtC("CODE LOCK", W / 2, H / 2 - 76, 22, new Color(200, 200, 200, 255));
            string shown = inter.Entry.PadRight(4, '_');
            TxtC(string.Join(" ", shown.Select(ch => ch.ToString())), W / 2, H / 2 - 30, 56, new Color(120, 255, 140, 255));
            TxtC("Enter - confirm   Backspace - erase   Esc - close", W / 2, H / 2 + 44, 16, new Color(170, 170, 170, 255));
        }

        if (debug)
        {
            var e = w.Enemy;
            Txt($"FPS {Raylib.GetFPS()}  pos {p.Pos.X:0.0},{p.Pos.Y:0.0},{p.Pos.Z:0.0}  room {w.Map.RoomName(p.Pos)}", 16, H - 90, 16, Color.Yellow);
            Txt($"caretaker {e.State} in {w.Map.RoomName(e.Pos)}  at {e.Pos.X:0.0},{e.Pos.Y:0.0},{e.Pos.Z:0.0}  code {pz.Code}", 16, H - 68, 16, Color.Yellow);
        }
    }

    private void DrawHudBottom(int W, int H)
    {
        var p = w.Player;
        string hs = p.Held != null ? "In hand: " + p.Held.Name + (p.Held.Id == "Crossbow" ? $" ({p.Held.Charges} bolts)" : "") : "Hands empty";
        Txt(hs, 16, H - 36, 20, Color.White);
        Raylib.DrawRectangle(W / 2 - 80, H - 26, 160, 8, new Color(0, 0, 0, 150));
        Raylib.DrawRectangle(W / 2 - 80, H - 26, (int)(160 * Math.Clamp(p.Stamina, 0f, 1f)), 8,
            p.Exhausted ? new Color(200, 70, 60, 255) : new Color(120, 200, 120, 255));
        Txt("Noise", W - 250, H - 40, 16, new Color(200, 200, 200, 255));
        Raylib.DrawRectangle(W - 130, H - 36, 114, 10, new Color(0, 0, 0, 150));
        Color nc = p.NoiseLevel > 0.7f ? new Color(230, 70, 60, 255) : (p.NoiseLevel > 0.3f ? new Color(230, 190, 60, 255) : new Color(110, 190, 110, 255));
        Raylib.DrawRectangle(W - 130, H - 36, (int)(114 * Math.Clamp(p.NoiseLevel, 0f, 1f)), 10, nc);
    }
}
