using System.Numerics;
using System.Text.RegularExpressions;
using Raylib_cs;

namespace StealthHorror;

/// <summary>Рівні складності.</summary>
public enum Difficulty { Practice, Easy, Normal, Hard, Nightmare }

/// <summary>
/// Глобальні налаштування: мова та складність (зберігаються у settings.txt поруч із грою).
/// Швидкості порівнюються зі швидкістю БІГУ гравця (4.1 м/с). Базова швидкість погоні сторожихи — 3.3 м/с.
///   Легко    : 3.3 м/с  (повільніша за гравця, ~0.80x)
///   Середньо : 4.1 м/с  (така ж, як гравець, 1.0x)
///   Складно  : 4.6 м/с  (трохи швидша, ~1.12x)
///   Кошмар   : 5.6 м/с  (набагато швидша), а гравець повільніший (x0.8 -> біг 3.3 м/с, тобто ~1.7x)
/// </summary>
public static class Cfg
{
    public static bool Ua = true;
    public static Difficulty Diff = Difficulty.Normal;
    public const int MaxDays = 5;

    private const string FileName = "settings.txt";

    /// <summary>Практика: сторожихи в будинку немає.</summary>
    public static bool NoEnemy => Diff == Difficulty.Practice;

    /// <summary>Множник усіх швидкостей сторожихи (базова погоня 3.3 м/с).</summary>
    public static float EnemySpeed => Diff switch
    {
        Difficulty.Easy => 1.00f,
        Difficulty.Normal => 1.24f,
        Difficulty.Hard => 1.40f,
        Difficulty.Nightmare => 1.70f,
        _ => 1.00f
    };

    /// <summary>Множник швидкості гравця.</summary>
    public static float PlayerSpeed => Diff == Difficulty.Nightmare ? 0.80f : 1f;

    /// <summary>Множник слуху та зору сторожихи.</summary>
    public static float SenseMul => Diff switch
    {
        Difficulty.Easy => 0.85f,
        Difficulty.Normal => 1.00f,
        Difficulty.Hard => 1.10f,
        Difficulty.Nightmare => 1.25f,
        _ => 1.00f
    };

    public static string DiffName(Difficulty d) => d switch
    {
        Difficulty.Practice => "Practice",
        Difficulty.Easy => "Easy",
        Difficulty.Normal => "Normal",
        Difficulty.Hard => "Hard",
        Difficulty.Nightmare => "Nightmare",
        _ => "Normal"
    };

    public static string DiffDesc(Difficulty d) => d switch
    {
        Difficulty.Practice => "Nobody is home. Explore and learn the puzzles.",
        Difficulty.Easy => "She is slower than you.",
        Difficulty.Normal => "She is as fast as you.",
        Difficulty.Hard => "She is a bit faster than you.",
        Difficulty.Nightmare => "She is much faster, and you are slower.",
        _ => ""
    };

    public static void CycleDifficulty(int dir)
    {
        int n = Enum.GetValues<Difficulty>().Length;
        Diff = (Difficulty)(((int)Diff + dir + n) % n);
        Save();
    }

    public static void ToggleLanguage() { Ua = !Ua; Save(); }

    public static void Load()
    {
        try
        {
            if (!File.Exists(FileName)) return;
            foreach (var line in File.ReadAllLines(FileName))
            {
                var kv = line.Split('=', 2);
                if (kv.Length != 2) continue;
                string k = kv[0].Trim().ToLowerInvariant(), v = kv[1].Trim();
                if (k == "lang") Ua = v.ToLowerInvariant() != "en";
                else if (k == "difficulty" && Enum.TryParse<Difficulty>(v, true, out var d)) Diff = d;
            }
        }
        catch { /* налаштування не критичні */ }
    }

    public static void Save()
    {
        try { File.WriteAllLines(FileName, new[] { "lang=" + (Ua ? "ua" : "en"), "difficulty=" + Diff }); }
        catch { }
    }
}

/// <summary>
/// Переклад. Ключ — англійський рядок, який гра формує як і раніше; переклад підставляється лише під час малювання.
/// Точні рядки — зі словника, рядки з числами/назвами — за шаблонами.
/// </summary>
public static class Loc
{
    private static readonly Dictionary<string, string> D = new();
    private static readonly List<(Regex re, string ua)> P = new();
    private static readonly Dictionary<string, string> cache = new();

    public static string T(string s)
    {
        if (!Cfg.Ua || string.IsNullOrEmpty(s)) return s;
        if (cache.TryGetValue(s, out var c)) return c;
        string r = Translate(s);
        if (cache.Count > 3000) cache.Clear();
        cache[s] = r;
        return r;
    }

    private static string Translate(string s)
    {
        if (D.TryGetValue(s, out var d)) return d;
        foreach (var (re, ua) in P)
        {
            var m = re.Match(s);
            if (!m.Success) continue;
            string r = ua;
            for (int i = 1; i < m.Groups.Count; i++)
                r = r.Replace("{" + (i - 1) + "}", Translate(m.Groups[i].Value));
            return r;
        }
        return s;
    }

    private static void A(string en, string ua) => D[en] = ua;
    private static void R(string pattern, string ua) => P.Add((new Regex("^" + pattern + "$", RegexOptions.Singleline), ua));

    static Loc()
    {
        // ---------------- меню ----------------
        A("THE CARETAKER", "СТОРОЖИХА");
        A("She cannot see. She hears everything.", "Вона не бачить. Вона чує все.");
        A("WASD - move      Mouse - look      Shift - run (loud!)      Ctrl / C - crouch (quiet)",
          "WASD - рух      Миша - огляд      Shift - біг (гучно!)      Ctrl / C - присісти (тихо)");
        A("E - interact / pick up / hide      G or Right mouse - throw      Q - drop      Left mouse - use item",
          "E - взаємодія / взяти / сховатися      G або права кнопка миші - кинути      Q - викинути      Ліва кнопка миші - використати");
        A("F - flashlight      Esc - pause      F1 - debug      F11 - fullscreen",
          "F - ліхтарик      Esc - пауза      F1 - налагодження      F11 - повний екран");
        A("Break five locks on the front door, open it and run outside.",
          "Зламай п'ять замків на вхідних дверях, відчини їх і тікай надвір.");
        A("You have five days. Each time she catches you, a new day begins.",
          "У тебе п'ять днів. Щоразу, коли вона ловить тебе, починається новий день.");
        A("Practice: she is not here. You have all the time you need.",
          "Практика: її тут немає. Часу в тебе скільки завгодно.");
        A("assets folder not found - run Start_Generate_Assets.bat first (placeholder shapes will be used).",
          "папку assets не знайдено - спочатку запусти Start_Generate_Assets.bat (буде використано прості фігури).");
        R(@"Looked in: (.+)", "Шукав тут: {0}");
        A("START GAME", "ПОЧАТИ ГРУ");
        A("Difficulty", "Складність");
        A("Language", "Мова");
        A("Practice", "Практика");
        A("Easy", "Легко");
        A("Normal", "Середня");
        A("Hard", "Складно");
        A("Nightmare", "Кошмар");
        A("Nobody is home. Explore and learn the puzzles.", "У домі нікого немає. Досліджуй і вивчай загадки.");
        A("She is slower than you.", "Вона повільніша за тебе.");
        A("She is as fast as you.", "Вона така ж швидка, як ти.");
        A("She is a bit faster than you.", "Вона трохи швидша за тебе.");
        A("She is much faster, and you are slower.", "Вона набагато швидша, а ти повільніший.");
        A("W/S or Up/Down - select      A/D or Left/Right - change      Enter - confirm",
          "W/S або Вгору/Вниз - вибір      A/D або Вліво/Вправо - змінити      Enter - підтвердити");
        A("Press ENTER to start", "Натисни ENTER, щоб почати");

        // ---------------- екрани ----------------
        A("Find a way out.", "Знайди вихід.");
        A("The last chance.", "Останній шанс.");
        A("She listens harder.", "Вона слухає уважніше.");
        A("Nobody is home. Explore in peace.", "У домі нікого немає. Досліджуй спокійно.");
        A("PAUSED", "ПАУЗА");
        A("Esc or Enter - resume", "Esc або Enter - продовжити");
        A("YOU ESCAPED!", "ТИ ВТІК!");
        A("YOU NEVER LEFT", "ТИ ТАК І НЕ ВТІК");
        A("Five days. Five times she found you.", "П'ять днів. П'ять разів вона тебе знайшла.");
        A("Press ENTER for the title screen", "Натисни ENTER, щоб повернутися в меню");
        R(@"Free on day (\d+) of (\d+)\.", "Свобода на {0}-й день з {1}.");
        R(@"Day (\d+)", "День {0}");
        R(@"Day (\d+) / (\d+)", "День {0} / {1}");

        // ---------------- HUD ----------------
        A("Hidden - stay quiet", "Ти сховався - сиди тихо");
        A("You are stuck!", "Ти застряг!");
        A("CODE LOCK", "КОДОВИЙ ЗАМОК");
        A("Enter - confirm   Backspace - erase   Esc - close", "Enter - підтвердити   Backspace - стерти   Esc - закрити");
        A("Type 4 digits, Enter to confirm, Esc to cancel", "Введи 4 цифри, Enter - підтвердити, Esc - скасувати");
        A("Noise", "Шум");
        A("Hands empty", "Руки порожні");
        R(@"Front door locks open: (\d+)/(\d+)", "Замків відкрито: {0}/{1}");
        R(@"In hand: (.+) \((\d+) bolts\)", "У руці: {0} (болтів: {1})");
        R(@"In hand: (.+)", "У руці: {0}");

        // ---------------- предмети ----------------
        A("Hammer", "Молоток");
        A("Cutting pliers", "Кусачки");
        A("Master key", "Майстер-ключ");
        A("Safe key", "Ключ від сейфа");
        A("Shed key", "Ключ від сараю");
        A("Screwdriver", "Викрутка");
        A("Cogwheels", "Зубчасті колеса");
        A("Melon", "Диня");
        A("Teddy bear", "Плюшевий ведмедик");
        A("Bear trap", "Капкан");
        A("Crossbow", "Арбалет");
        A("the master key", "майстер-ключ");
        A("the shed key", "ключ від сараю");
        A("the safe key", "ключ від сейфа");
        A("a key", "ключ");

        // ---------------- підказки ----------------
        R(@"E: swap for (.+)", "E: обміняти на: {0}");
        R(@"E: pick up (.+)", "E: підняти: {0}");
        R(@"E: unlock with (.+)", "E: відімкнути: {0}");
        R(@"Locked \(needs (.+)\)", "Зачинено (потрібен {0})");
        A("E: leave the hiding spot", "E: вилізти з укриття");
        A("E: close the door", "E: зачинити двері");
        A("E: open the door", "E: відчинити двері");
        R(@"E: smash the boards \((\d+) hits left\)", "E: розбити дошки (ударів лишилось: {0})");
        A("Boards nailed across the door (needs a hammer)", "Двері забиті дошками (потрібен молоток)");
        A("Hold E: unscrew the padlock hasp", "Тримай E: відкрутити засув навісного замка");
        A("Padlock hasp (needs a screwdriver)", "Засув замка (потрібна викрутка)");
        A("E: enter the 4-digit code", "E: ввести 4-значний код");
        R(@"E: cut a wire \((\d+) left\)", "E: перерізати дріт (лишилось: {0})");
        A("Live wires (needs cutting pliers)", "Дроти під напругою (потрібні кусачки)");
        A("E: turn the master key", "E: повернути майстер-ключ");
        A("Big lock (needs the master key)", "Великий замок (потрібен майстер-ключ)");
        A("The door is open - RUN!", "Двері відчинені - БІЖИ!");
        A("E: OPEN THE FRONT DOOR", "E: ВІДЧИНИТИ ВХІДНІ ДВЕРІ");
        R(@"Front door: (\d+) of 5 locks left", "Вхідні двері: лишилось замків: {0} з 5");
        A("E: push the wardrobe", "E: відсунути шафу");
        A("E: hide under the bed", "E: сховатися під ліжком");
        A("E: hide in the wardrobe", "E: сховатися в шафі");
        A("E: open the drawer", "E: відкрити шухляду");
        A("E: open the chest", "E: відкрити скриню");
        A("E: touch the piano keys", "E: торкнутися клавіш піаніно");
        A("E: open the fridge", "E: відкрити холодильник");
        A("Microwave is running...", "Мікрохвильовка працює...");
        A("E: start the microwave (rings in 8 s)", "E: запустити мікрохвильовку (дзвінок через 8 с)");
        A("E: read the note in the safe", "E: прочитати записку в сейфі");
        A("E: open the safe", "E: відкрити сейф");
        A("Safe (needs a key)", "Сейф (потрібен ключ)");
        A("E: climb down into the hatch", "E: спуститися в люк");
        A("E: climb up the ladder", "E: піднятися драбиною");
        A("E: install the cogwheels", "E: встановити зубчасті колеса");
        A("Guillotine (the mechanism has no gears)", "Гільйотина (в механізмі бракує коліс)");
        A("E: put the melon under the blade", "E: покласти диню під лезо");
        A("Guillotine (ready)", "Гільйотина (готова)");
        A("The bucket is empty", "Відро порожнє");
        A("E: turn the crank", "E: покрутити ручку");

        // ---------------- повідомлення ----------------
        A("Find a way out. Five locks hold the front door.", "Знайди вихід. П'ять замків тримають вхідні двері.");
        A("Practice mode: nobody is home. Five locks hold the front door.",
          "Практика: у домі нікого немає. П'ять замків тримають вхідні двері.");
        R(@"Day (\d+)\. She is listening\.\.\.", "День {0}. Вона прислухається...");
        R(@"Picked up: (.+)", "Взято: {0}");
        A("Dropped.", "Викинуто.");
        A("It is locked.", "Зачинено.");
        A("Unlocked.", "Відімкнено.");
        A("She stepped into your trap!", "Вона наступила на твій капкан!");
        A("A bear trap! You are stuck - she heard it!", "Капкан! Ти застряг - вона почула!");
        A("The crossbow is empty.", "Арбалет порожній.");
        R(@"Direct hit! She is down for a moment\. Bolts left: (\d+)", "Влучив! Вона на мить упала. Болтів лишилось: {0}");
        R(@"Missed\. Bolts left: (\d+)", "Промах. Болтів лишилось: {0}");
        A("Trap set. If she walks over it, she is stuck.", "Капкан поставлено. Якщо вона наступить, то застрягне.");
        A("The wardrobe slides away: there is a door behind it.", "Шафа відсунулась: за нею двері.");
        A("Note: \"She is blind, but hears everything. Crouch (Ctrl). Hide before she sees you. " +
          "Five locks hold the front door.\"",
          "Записка: \"Вона сліпа, але чує все. Присідай (Ctrl). Ховайся, поки вона тебе не побачила. " +
          "П'ять замків тримають вхідні двері.\"");
        A("Front door: boards, padlock, code, wires, big lock.", "Вхідні двері: дошки, навісний замок, код, дроти, великий замок.");
        A("Note: \"Cogwheels fix the guillotine. The melon is not a melon. The safe key is inside.\"",
          "Записка: \"Зубчасті колеса полагодять гільйотину. Диня - не диня. Ключ від сейфа всередині.\"");
        A("Cogwheels -> guillotine -> cut the melon -> safe key.", "Колеса -> гільйотина -> розрізати диню -> ключ від сейфа.");
        A("The piano rings through the house...", "Піаніно лунає по всьому дому...");
        A("Empty. Something rotten, long ago.", "Порожньо. Щось давно згнило.");
        A("Microwave started. It will ring in 8 seconds - a good lure.", "Мікрохвильовку запущено. Вона задзвенить за 8 секунд - гарна принада.");
        R(@"Note: ""The door code is (\d+)\.""", "Записка: \"Код від дверей - {0}.\"");
        R(@"Inside the safe: a note\. ""The door code is (\d+)\.""", "У сейфі записка: \"Код від дверей - {0}.\"");
        R(@"Front door code: (\d+)", "Код вхідних дверей: {0}");
        A("The cogwheels click into place. The blade works again.", "Зубчасті колеса стали на місце. Лезо знову працює.");
        A("SPLAT! The melon splits - a key was inside! That was loud...", "ХЛЮП! Диня розкололась - всередині був ключ! Це було гучно...");
        A("Nothing more on the rope.", "На мотузці більше нічого.");
        A("A rusty key hangs on the bucket rope.", "На мотузці відра висить іржавий ключ.");
        A("The boards fall apart.", "Дошки розвалилися.");
        R(@"CRACK! (\d+) more hits\.", "ТРІСК! Ще ударів: {0}.");
        A("The padlock hasp comes off.", "Засув замка відвалився.");
        A("All wires cut.", "Усі дроти перерізано.");
        R(@"Snip! (\d+) wires left\.", "Клац! Лишилось дротів: {0}.");
        A("The big lock turns.", "Великий замок прокрутився.");
        A("All five locks are open! Open the front door and RUN!", "Усі п'ять замків відкрито! Відчини вхідні двері й БІЖИ!");
        A("THE DOOR IS OPEN! RUN OUTSIDE!", "ДВЕРІ ВІДЧИНЕНО! БІЖИ НАДВІР!");
        A("The code lock opens.", "Кодовий замок відчинився.");
        A("Wrong code.", "Хибний код.");
        A("The raven shrieks! She heard it!", "Крук верещить! Вона почула!");
        A("A heavy safe. The keyhole is small.", "Важкий сейф. Замкова щілина маленька.");
        A("The blade is stuck. Some cogwheels are missing.", "Лезо заїло. Бракує зубчастих коліс.");
        A("The blade is ready. Something needs to be cut.", "Лезо готове. Треба щось розрізати.");
        R(@"(\d+) locks are still holding the door\.", "Двері досі тримають замки: {0}.");
        A("You fell out of the world... she carries you back.", "Ти випав зі світу... вона несе тебе назад.");
        A("The rotten plank snaps!", "Гнила дошка зламалась!");
        A("Ouch! That was a bad fall.", "Ой! Боляче впав.");
        // --- сенсорне керування (Android) ---
        A("RUN", "БІГ"); A("SNEAK", "ТИХО"); A("LIGHT", "СВІТЛО"); A("USE", "ВЖИТИ");
        A("THROW", "КИНУТИ"); A("DROP", "ВИКИНУТИ");
        A("Left stick - move     Drag right side - look", "Лівий стік - рух     Права частина екрана - огляд");
        A("E - interact / pick up / hide / hold to unscrew", "E - взаємодія / взяти / сховатись");
        A("RUN is loud, SNEAK is quiet. Tap them to toggle.", "БІГ гучний, ТИХО - тихий. Торкнись, щоб увімкнути.");
        A("LIGHT - flashlight     USE / THROW / DROP - item in hand", "СВІТЛО - ліхтар     ВЖИТИ / КИНУТИ / ВИКИНУТИ - предмет");
        A("Tap a row to select / change", "Торкнись рядка, щоб вибрати / змінити");
        A("Tap to resume", "Торкнись, щоб продовжити");
        A("Tap for the title screen", "Торкнись, щоб повернутись до меню");
    }
}

/// <summary>
/// Пошук файлів моделей. Гра шукає папку assets у поточній папці, поруч із програмою і в усіх батьківських папках
/// та бере файл із першої, де він є, - тож моделі знайдуться, навіть якщо частину файлів розпаковано в інше місце.
/// </summary>
public static class AssetPaths
{
    private static List<string>? dirs;

    public static IReadOnlyList<string> Dirs
    {
        get
        {
            if (dirs != null) return dirs;
            var list = new List<string>();
            void AddUp(string start)
            {
                try
                {
                    var d = new DirectoryInfo(start);
                    for (int i = 0; i < 6 && d != null; i++, d = d.Parent)
                    {
                        string c = Path.Combine(d.FullName, "assets");
                        if (Directory.Exists(c) && !list.Contains(c)) list.Add(c);
                    }
                }
                catch { }
            }
            AddUp(Directory.GetCurrentDirectory());
            AddUp(AppContext.BaseDirectory);
            dirs = list;
            return list;
        }
    }

#if ANDROID
    // На Android моделі лежать усередині APK (assets/). Raylib читає їх через AAssetManager за ім'ям
    // відносно кореня assets/, тому "шлях" - це просто ім'я файлу. Перелік файлів - у assets/filelist.txt.
    private static HashSet<string>? apk;

    private static HashSet<string> Apk()
    {
        if (apk != null) return apk;
        apk = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            string txt = Raylib.LoadFileText("filelist.txt");
            foreach (var line in txt.Split('\n'))
            {
                string s = line.Trim();
                if (s.Length > 0) apk.Add(s);
            }
        }
        catch { }
        return apk;
    }

    public static string? Resolve(string file)
    {
        string f = file.Replace('\\', '/');
        return Apk().Contains(f) ? f : null;
    }
#else
    public static string? Resolve(string file)
    {
        foreach (var d in Dirs)
        {
            string p = Path.Combine(d, file);
            if (File.Exists(p)) return p;
        }
        return null;
    }
#endif

    public static string Describe() => Dirs.Count > 0 ? string.Join(" ; ", Dirs) : Path.Combine(Directory.GetCurrentDirectory(), "assets");
}

/// <summary>Діагностика завантаження моделей: пише model_log.txt поруч із грою (для пошуку проблем із текстурами).</summary>
public static class Diag
{
    private static readonly List<string> lines = new();
    public static void Log(string s) => lines.Add(s);

    public static unsafe void LogModel(string file, string path, Model m)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(file).Append(": meshes=").Append(m.MeshCount).Append(" materials=").Append(m.MaterialCount)
          .Append("  <- ").Append(path);
        lines.Add(sb.ToString());
        for (int i = 0; i < m.MaterialCount; i++)
        {
            var t = m.Materials[i].Maps[(int)MaterialMapIndex.Albedo].Texture;
            lines.Add($"    material {i}: albedo texture id={t.Id} size={t.Width}x{t.Height}" + (t.Id <= 1 ? "   <-- БЕЗ ТЕКСТУРИ" : ""));
        }
    }

    public static void Flush()
    {
        try
        {
            var head = new List<string>
            {
                "model_log.txt - діагностика завантаження моделей",
                "cwd: " + Directory.GetCurrentDirectory(),
                "assets dirs: " + AssetPaths.Describe(),
                ""
            };
            head.Insert(2, "exe folder: " + AppContext.BaseDirectory);
            head.AddRange(lines);
            // пишемо і поруч із .exe, і в поточну папку - де б ти не запускав гру
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "model_log.txt"), head);
            string cwdLog = Path.Combine(Directory.GetCurrentDirectory(), "model_log.txt");
            if (Path.GetFullPath(cwdLog) != Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "model_log.txt")))
                File.WriteAllLines(cwdLog, head);
        }
        catch { }
    }
}

/// <summary>Малювання тексту: піксельний шрифт із кирилицею (Press Start 2P) + автопереклад.</summary>
public static class Ui
{
    private static Font font;
    private static bool ok;
    private const float Scale = 0.62f;
    public static bool FontOk => ok;

    public static void Load(string assetsDir)
    {
#if ANDROID
        string? path = AssetPaths.Resolve("fonts/PressStart2P-Regular.ttf");
        if (path == null) return;
#else
        string[] cands =
        {
            Path.Combine(Directory.GetCurrentDirectory(), "fonts", "PressStart2P-Regular.ttf"),
            Path.Combine(assetsDir, "..", "fonts", "PressStart2P-Regular.ttf"),
            Path.Combine(AppContext.BaseDirectory, "fonts", "PressStart2P-Regular.ttf"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "fonts", "PressStart2P-Regular.ttf"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fonts", "PressStart2P-Regular.ttf"),
            @"C:\Windows\Fonts\consola.ttf",
        };
        string? path = null;
        foreach (var c in cands) if (File.Exists(c)) { path = c; break; }
        if (path == null) return;
#endif

        var cps = new List<int>();
        for (int i = 32; i < 127; i++) cps.Add(i);
        cps.Add(0x401); cps.Add(0x451);
        cps.Add(0x404); cps.Add(0x454);
        cps.Add(0x406); cps.Add(0x456);
        cps.Add(0x407); cps.Add(0x457);
        cps.Add(0x490); cps.Add(0x491);
        for (int i = 0x410; i <= 0x44F; i++) cps.Add(i);
        var arr = cps.ToArray();

        font = Raylib.LoadFontEx(path, 32, arr, arr.Length);
        if (font.GlyphCount > 0)
        {
            Raylib.SetTextureFilter(font.Texture, TextureFilter.Point);
            ok = true;
        }
    }

    public static void Unload()
    {
        if (ok) Raylib.UnloadFont(font);
        ok = false;
    }

    public static int Measure(string s, int size)
    {
        s = Loc.T(s);
        if (!ok) return Raylib.MeasureText(s, size);
        return (int)Raylib.MeasureTextEx(font, s, size * Scale, 0f).X;
    }

    /// <summary>Малює вже відомий рядок (переклад підставляється автоматично).</summary>
    public static void Draw(string s, int x, int y, int size, Color c)
    {
        s = Loc.T(s);
        if (!ok) { Raylib.DrawText(s, x, y, size, c); return; }
        Raylib.DrawTextEx(font, s, new Vector2(x, y + size * 0.1f), size * Scale, 0f, c);
    }
}
