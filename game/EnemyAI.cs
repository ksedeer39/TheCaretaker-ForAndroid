// ============================================================================
//  EnemyAI.cs — сліпа сторожиха: патруль по waypoints на всіх поверхах, слух,
//  зір (raycast), перевірка ліжок/шаф, розстановка капканів, оглушення.
// ============================================================================
using System.Numerics;
using Raylib_cs;

namespace StealthHorror;

public enum EnemyState { Wait, Patrol, Investigate, Chase, Search, CheckHide, PlaceTrap, Distracted, Attack, Stunned }

public sealed class Caretaker
{
    private const float WalkSpeed = 1.7f, InvestigateSpeed = 2.2f, RunSpeed = 3.3f;

    private readonly World w;
    private readonly HouseMap map;
    private readonly DoorDef shedDoor;
    private readonly Random rng = new();

    public Vector3 Pos;
    public float Yaw;                       // градуси; вперед = (sin, 0, cos)
    public EnemyState State = EnemyState.Wait;
    public bool Moving, Running;
    public float AnimT, AttackT;

    private float stateT, waitFor = 2f, stunT, trapTimer = 45f, humTimer = 10f, teddyCd, lostT, stuckT, footDist, replanT;
    private int hideChecksLeft;
    private Vector3 finalGoal, lastKnown, investigatePos, distractPos, trapSpot;
    private bool hasGoal;
    private Furniture? checkFurn;
    private string lastChecked = "";
    private List<int> path = new();
    private int pathI;

    private float DayScale => 1f + 0.05f * (w.Day - 1);
    private float VisionRange => (6.5f + 0.4f * (w.Day - 1)) * Cfg.SenseMul;
    public Vector3 Forward => new(MathF.Sin(Yaw * MathF.PI / 180f), 0f, MathF.Cos(Yaw * MathF.PI / 180f));

    public Caretaker(World world)
    {
        w = world;
        map = world.Map;
        shedDoor = map.Doors.First(d => d.Id == "ShedDoor");
    }

    public void Reset(Vector3 pos)
    {
        Pos = Cfg.NoEnemy ? new Vector3(0f, -500f, 0f) : pos;   // практика: сторожихи немає
        Yaw = 0f; State = EnemyState.Wait; stateT = 0f; waitFor = 2f;
        path.Clear(); pathI = 0; hasGoal = false; Moving = false; Running = false; AttackT = 0f;
        stunT = 0f; stuckT = 0f; lostT = 0f; trapTimer = 40f; checkFurn = null;
    }

    public void Stun(float secs)
    {
        State = EnemyState.Stunned; stunT = secs; Moving = false; Running = false;
        path.Clear(); hasGoal = false;
        w.Sfx.PlayAt("scream", Pos, w.Player.Pos, 40f, 0.7f);
    }

    /// <summary>Гравець сховався: якщо сторожиха це "відчула" — іде перевіряти.</summary>
    public void NotifyHide(Furniture f)
    {
        if (Cfg.NoEnemy || State == EnemyState.Stunned || State == EnemyState.Attack) return;
        Vector3 eye = Pos + new Vector3(0f, 1.45f, 0f);
        Vector3 tgt = w.Player.Pos + new Vector3(0f, 1f, 0f);
        float dist = Vector3.Distance(eye, tgt);
        if (dist > 9f || MathF.Abs(eye.Y - tgt.Y) > 2.6f) return;
        Vector3 d = tgt - eye;
        float flat = MathF.Max(0.01f, MathF.Sqrt(d.X * d.X + d.Z * d.Z));
        float dot = (Forward.X * d.X + Forward.Z * d.Z) / flat;
        if (flat > 2f && dot < 0.1f) return;
        if (!map.LineOfSight(eye, tgt)) return;
        StartCheck(f, 1);
    }

    // ------------------------------------------------------------------ головний цикл
    public void Update(float dt)
    {
        var p = w.Player;
        if (Cfg.NoEnemy)
        {
            // Практика: сторожиха вимкнена, шуми ніхто не чує
            Pos = new Vector3(0f, -500f, 0f);
            State = EnemyState.Wait; Moving = false; Running = false;
            w.Noise.Pending.Clear();
            return;
        }
        teddyCd -= dt;
        AnimT += dt;
        Moving = false;

        if (State == EnemyState.Stunned)
        {
            w.Noise.Pending.Clear();
            stunT -= dt;
            if (stunT <= 0f) { State = EnemyState.Search; stateT = 0f; }
            return;
        }
        if (State == EnemyState.Attack)
        {
            AttackT += dt;
            FaceTo(p.Pos);
            if (AttackT >= 0.55f)
            {
                if (Geo.Flat(Pos, p.Pos) < 1.9f) w.PlayerCaught();
                State = EnemyState.Wait; stateT = 0f; waitFor = 5f;
            }
            return;
        }

        DrainNoise();

        bool sees = CanSee();
        if (sees)
        {
            lastKnown = p.Pos; lostT = 0f;
            if (State != EnemyState.Chase) StartChase();
        }

        switch (State)
        {
            case EnemyState.Chase: UpdateChase(dt, sees); break;
            case EnemyState.Investigate:
                if (FollowPath(InvestigateSpeed * Cfg.EnemySpeed, dt)) { State = EnemyState.Search; stateT = 0f; }
                break;
            case EnemyState.Search: UpdateSearch(dt); break;
            case EnemyState.CheckHide: UpdateCheckHide(dt); break;
            case EnemyState.PlaceTrap: UpdatePlaceTrap(dt); break;
            case EnemyState.Distracted: UpdateDistracted(dt); break;
            case EnemyState.Patrol:
                if (FollowPath(WalkSpeed * Cfg.EnemySpeed, dt)) { State = EnemyState.Wait; stateT = 0f; waitFor = 1.5f + (float)rng.NextDouble() * 2.5f; }
                break;
            default: UpdateWait(dt); break;
        }

        if (State == EnemyState.Patrol || State == EnemyState.Wait)
        {
            trapTimer -= dt;
            if (trapTimer <= 0f) StartTrap();
        }

        humTimer -= dt;
        if (humTimer <= 0f)
        {
            humTimer = 14f + (float)rng.NextDouble() * 14f;
            if (State != EnemyState.Chase) w.Sfx.PlayAt("hum", Pos, p.Pos, 24f, 0.9f + (float)rng.NextDouble() * 0.2f);
        }
    }

    // ------------------------------------------------------------------ відчуття
    private bool CanSee()
    {
        var p = w.Player;
        if (p.Hidden) return false;
        Vector3 eye = Pos + new Vector3(0f, 1.45f, 0f);
        Vector3 tgt = p.Pos + new Vector3(0f, p.Crouching ? 0.9f : 1.45f, 0f);
        Vector3 d = tgt - eye;
        float flat = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
        float range = VisionRange * (p.Crouching ? 0.65f : 1f);
        if (flat > range || MathF.Abs(d.Y) > 2.6f) return false;
        float dot = flat > 0.01f ? (Forward.X * d.X + Forward.Z * d.Z) / flat : 1f;
        if (flat > 2.2f && dot < 0.35f) return false;
        return map.LineOfSight(eye, tgt);
    }

    private void DrainNoise()
    {
        var bus = w.Noise.Pending;
        for (int i = 0; i < bus.Count; i++) HandleNoise(bus[i]);
        bus.Clear();
    }

    private void HandleNoise(NoiseEvent ev)
    {
        if (State == EnemyState.Stunned || State == EnemyState.Attack) return;
        float dx = ev.Pos.X - Pos.X, dz = ev.Pos.Z - Pos.Z, dy = (ev.Pos.Y - Pos.Y) * 2.2f;
        float dist = MathF.Sqrt(dx * dx + dz * dz + dy * dy);
        float hear = ev.Radius * (1f + 0.06f * (w.Day - 1)) * Cfg.SenseMul;
        if (dist > hear) return;

        if (ev.Kind == NoiseKind.Teddy)
        {
            if (teddyCd <= 0f && State != EnemyState.Chase) StartDistract(ev.Pos);
            return;
        }
        if (State == EnemyState.Chase || State == EnemyState.Distracted) return;
        StartInvestigate(ev.Pos);
    }

    // ------------------------------------------------------------------ старти станів
    private void StartChase()
    {
        State = EnemyState.Chase; lostT = 0f; path.Clear(); hasGoal = false; replanT = 0f;
        w.Sfx.PlayAt("scream", Pos, w.Player.Pos, 40f, 0.6f);
    }

    private void StartInvestigate(Vector3 pos)
    {
        State = EnemyState.Investigate; investigatePos = pos; stateT = 0f;
        PlanPathTo(pos);
    }

    private void StartDistract(Vector3 pos)
    {
        State = EnemyState.Distracted; distractPos = pos; stateT = 0f;
        PlanPathTo(pos);
    }

    private void StartCheck(Furniture f, int checks)
    {
        State = EnemyState.CheckHide; checkFurn = f; hideChecksLeft = checks; stateT = 0f;
        lastChecked = f.Id;
        PlanPathTo(new Vector3(f.EntryPoint.X, f.Pos.Y, f.EntryPoint.Z));
    }

    private void StartTrap()
    {
        trapTimer = (35f + (float)rng.NextDouble() * 25f) / DayScale;
        var spots = map.TrapSpots.Where(s => w.Traps.All(t => Geo.Flat(t.Pos, s) > 4f || MathF.Abs(t.Pos.Y - s.Y) > 1.5f)).ToList();
        if (spots.Count == 0) return;
        trapSpot = spots[rng.Next(spots.Count)];
        State = EnemyState.PlaceTrap; stateT = 0f;
        PlanPathTo(trapSpot);
    }

    // ------------------------------------------------------------------ оновлення станів
    private void UpdateChase(float dt, bool sees)
    {
        var p = w.Player;
        Running = true;
        float speed = RunSpeed * Cfg.EnemySpeed;
        if (sees)
        {
            bool sameFloor = MathF.Abs(Pos.Y - p.Pos.Y) < 1.3f;
            if (sameFloor)
            {
                MoveToward(p.Pos, speed, dt);
                if (Geo.Flat(Pos, p.Pos) < 1.1f) { StartAttack(); return; }
            }
            else
            {
                replanT -= dt;
                if (replanT <= 0f || path.Count == 0) { PlanPathTo(p.Pos); replanT = 0.6f; }
                FollowPath(speed, dt);
            }
        }
        else
        {
            lostT += dt;
            replanT -= dt;
            if (path.Count == 0 && replanT <= 0f) { PlanPathTo(lastKnown); replanT = 1f; }
            FollowPath(speed, dt);
            if (lostT > 5.5f) { State = EnemyState.Search; stateT = 0f; path.Clear(); hasGoal = false; }
        }
        Running = true;
    }

    private void StartAttack()
    {
        State = EnemyState.Attack; AttackT = 0f; Running = false;
        w.Player.Frozen = true;
        w.Sfx.PlayAt("bang", Pos, w.Player.Pos, 30f, 0.8f);
    }

    private void UpdateSearch(float dt)
    {
        stateT += dt;
        Yaw += MathF.Sin(stateT * 1.6f) * 70f * dt;
        if (stateT > 5f)
        {
            var f = FindHideSpot(7f);
            if (f != null && rng.NextDouble() < 0.5) StartCheck(f, 1);
            else { State = EnemyState.Wait; stateT = 0f; waitFor = 0.5f; }
        }
    }

    private void UpdateWait(float dt)
    {
        stateT += dt;
        Yaw += MathF.Sin(stateT * 1.2f) * 35f * dt;
        if (stateT < waitFor) return;

        var f = FindHideSpot(8f);
        if (f != null && rng.NextDouble() < 0.3) { StartCheck(f, 1); return; }
        PickPatrolTarget();
    }

    private void UpdateCheckHide(float dt)
    {
        var p = w.Player;
        if (checkFurn == null) { State = EnemyState.Search; stateT = 0f; return; }
        if (path.Count > 0 || pathI < path.Count || Geo.Flat(Pos, checkFurn.EntryPoint) > 0.5f)
        {
            if (!FollowPath(InvestigateSpeed * Cfg.EnemySpeed, dt) && stuckT < 1.4f) return;
        }
        FaceTo(checkFurn.Pos);
        stateT += dt;
        if (stateT < 0.2f) { w.Puz.Pulse(checkFurn.Id, 1.6f); w.Sfx.PlayAt("door", Pos, p.Pos, 25f, 0.9f); }
        if (stateT < 1.3f) return;

        if (p.HiddenIn == checkFurn) { StartAttack(); return; }
        hideChecksLeft--;
        var next = hideChecksLeft > 0 ? FindHideSpot(6f) : null;
        if (next != null) StartCheck(next, hideChecksLeft);
        else { State = EnemyState.Search; stateT = 0f; }
    }

    private void UpdatePlaceTrap(float dt)
    {
        if (!FollowPath(WalkSpeed * Cfg.EnemySpeed, dt) && stuckT < 1.4f) return;
        stateT += dt;
        if (stateT < 1.4f) return;
        w.Traps.Add(new Trap { Pos = new Vector3(trapSpot.X, trapSpot.Y, trapSpot.Z), PlayerOwned = false });
        int own = w.Traps.Count(t => !t.PlayerOwned && t.Armed);
        if (own > 5) { var old = w.Traps.First(t => !t.PlayerOwned && t.Armed); w.Traps.Remove(old); }
        w.Sfx.PlayAt("snap", Pos, w.Player.Pos, 18f, 0.7f);
        State = EnemyState.Wait; stateT = 0f; waitFor = 1f;
    }

    private void UpdateDistracted(float dt)
    {
        if (path.Count > 0 && pathI < path.Count) { if (!FollowPath(InvestigateSpeed * Cfg.EnemySpeed, dt)) return; }
        else if (Geo.Flat(Pos, distractPos) > 0.5f && stuckT < 1.4f) { MoveToward(distractPos, InvestigateSpeed * Cfg.EnemySpeed, dt); return; }
        stateT += dt;
        Yaw += MathF.Sin(stateT * 2f) * 20f * dt;
        if (stateT > 7f) { teddyCd = 50f; State = EnemyState.Wait; stateT = 0f; waitFor = 1f; }
    }

    private Furniture? FindHideSpot(float range)
    {
        var list = map.Furnitures.Where(f => f.Hideable && f.Id != lastChecked &&
            MathF.Abs(f.Pos.Y - Pos.Y) < 1.6f && Geo.Flat(f.Pos, Pos) < range).ToList();
        return list.Count == 0 ? null : list[rng.Next(list.Count)];
    }

    private void PickPatrolTarget()
    {
        var p = w.Player;
        var cands = new List<Waypoint>();
        bool nearPlayer = rng.NextDouble() < 0.3;
        foreach (var wp in map.Waypoints)
        {
            if (!Passable(wp) || Geo.Flat(wp.Pos, Pos) < 5f && MathF.Abs(wp.Pos.Y - Pos.Y) < 1.5f) continue;
            if (nearPlayer && MathF.Abs(wp.Pos.Y - p.Pos.Y) > 1.5f) continue;
            cands.Add(wp);
        }
        if (cands.Count == 0) { stateT = 0f; waitFor = 1f; return; }
        var pick = cands[rng.Next(cands.Count)];
        PlanPathTo(pick.Pos);
        if (path.Count == 0) { stateT = 0f; waitFor = 0.5f; return; }
        State = EnemyState.Patrol;
    }

    // ------------------------------------------------------------------ навігація
    private bool Passable(Waypoint wp)
    {
        string id = wp.Id;
        if (id == "B_Tunnel") return false;
        if (!w.Puz.SecretRevealed && (id.StartsWith("A_") || id == "S_SecretDoor" || id == "S_Secret" || id == "S_AtticBot")) return false;
        if (id == "O_Shed" && shedDoor.Open < 0.5f) return false;
        return true;
    }

    private int NearestWp(Vector3 p)
    {
        int best = -1; float bd = float.MaxValue;
        foreach (var wp in map.Waypoints)
        {
            if (!Passable(wp)) continue;
            float dx = wp.Pos.X - p.X, dz = wp.Pos.Z - p.Z, dy = (wp.Pos.Y - p.Y) * 3f;
            float d = dx * dx + dz * dz + dy * dy;
            if (d < bd) { bd = d; best = wp.Index; }
        }
        return best;
    }

    private List<int> FindPath(int s, int g)
    {
        var open = new PriorityQueue<int, float>();
        var gs = new Dictionary<int, float> { [s] = 0f };
        var prev = new Dictionary<int, int>();
        open.Enqueue(s, 0f);
        while (open.TryDequeue(out int cur, out _))
        {
            if (cur == g) break;
            foreach (int nb in map.Waypoints[cur].Links)
            {
                if (!Passable(map.Waypoints[nb])) continue;
                float ng = gs[cur] + Vector3.Distance(map.Waypoints[cur].Pos, map.Waypoints[nb].Pos);
                if (!gs.TryGetValue(nb, out float old) || ng < old)
                {
                    gs[nb] = ng; prev[nb] = cur;
                    open.Enqueue(nb, ng + Vector3.Distance(map.Waypoints[nb].Pos, map.Waypoints[g].Pos));
                }
            }
        }
        var res = new List<int>();
        if (s != g && !prev.ContainsKey(g)) return res;
        for (int c = g; ; c = prev[c]) { res.Add(c); if (c == s) break; }
        res.Reverse();
        return res;
    }

    private void PlanPathTo(Vector3 goal)
    {
        int s = NearestWp(Pos), g = NearestWp(goal);
        path = (s < 0 || g < 0) ? new List<int>() : FindPath(s, g);
        pathI = 0; finalGoal = goal; hasGoal = true; stuckT = 0f;
    }

    /// <summary>true — дійшла до кінцевої мети (або застрягла надовго).</summary>
    private bool FollowPath(float speed, float dt)
    {
        while (pathI < path.Count)
        {
            Vector3 tgt = map.Waypoints[path[pathI]].Pos;
            if (Geo.Flat(Pos, tgt) < 0.45f && MathF.Abs(Pos.Y - tgt.Y) < 1.3f) { pathI++; stuckT = 0f; continue; }
            MoveToward(tgt, speed, dt);
            if (stuckT > 2f)
            {
                // застрягла (зачинені двері, меблі): телепорт на наступну точку
                Pos = tgt; stuckT = 0f; pathI++;
            }
            return false;
        }
        if (hasGoal && Geo.Flat(Pos, finalGoal) > 0.4f && MathF.Abs(Pos.Y - finalGoal.Y) < 1.6f && stuckT < 1.4f)
        {
            MoveToward(finalGoal, speed, dt);
            return false;
        }
        hasGoal = false;
        return true;
    }

    private void MoveToward(Vector3 g, float speed, float dt)
    {
        Vector3 d = new(g.X - Pos.X, 0f, g.Z - Pos.Z);
        float dist = d.Length();
        if (dist < 0.02f) return;
        Vector3 dir = d / dist;
        OpenDoorsAhead(dir);

        float step = MathF.Min(speed * dt, dist);
        Vector3 np = map.MoveAndSlide(Pos, dir * step, 0.3f, 1.6f);
        float moved = Geo.Flat(np, Pos);
        Pos = new Vector3(np.X, Pos.Y, np.Z);
        float sy = map.SurfaceY(Pos, 0.6f);
        if (!float.IsNegativeInfinity(sy)) Pos = new Vector3(Pos.X, sy, Pos.Z);

        TurnToward(dir, dt);
        if (moved < step * 0.25f) stuckT += dt; else stuckT = MathF.Max(0f, stuckT - dt);

        Moving = true;
        Running = speed > 2.8f;
        footDist += moved;
        if (footDist > (Running ? 1.0f : 1.4f))
        {
            footDist = 0f;
            w.Sfx.PlayAt("step", Pos, w.Player.Pos, Running ? 18f : 12f, 0.55f);
        }
    }

    private void OpenDoorsAhead(Vector3 dir)
    {
        foreach (var d in map.Doors)
        {
            if (d.Hidden || !d.Blocks || d.Id == "Front" || d.Id == "ShedDoor") continue;
            if (MathF.Abs(d.BaseY - Pos.Y) > 1.6f || w.Puz.DoorWantsOpen(d)) continue;
            Vector3 c = d.Center;
            Vector3 to = new(c.X - Pos.X, 0f, c.Z - Pos.Z);
            float dist = to.Length();
            if (dist < 0.05f || dist > 1.6f) continue;
            if (Vector3.Dot(to / dist, dir) < 0.3f) continue;
            d.Lock = LockKind.None;
            w.Puz.SetDoor(d, true);
            w.Sfx.PlayAt("door", c, w.Player.Pos, 22f, 0.9f);
        }
    }

    private void TurnToward(Vector3 dir, float dt)
    {
        float target = MathF.Atan2(dir.X, dir.Z) * 180f / MathF.PI;
        float diff = target - Yaw;
        while (diff > 180f) diff -= 360f;
        while (diff < -180f) diff += 360f;
        float maxTurn = 280f * dt;
        Yaw += Math.Clamp(diff, -maxTurn, maxTurn);
    }

    private void FaceTo(Vector3 p)
    {
        Vector3 d = new(p.X - Pos.X, 0f, p.Z - Pos.Z);
        if (d.LengthSquared() < 0.0001f) return;
        Yaw = MathF.Atan2(d.X, d.Z) * 180f / MathF.PI;
    }
}
