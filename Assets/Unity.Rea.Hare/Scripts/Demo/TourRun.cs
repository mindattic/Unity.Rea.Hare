using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using Unity.Rea.Hare.Arena;
using Unity.Rea.Hare.Enemies;
using Unity.Rea.Hare.Flow;
using Unity.Rea.Hare.Player;
using Unity.Rea.Hare.Rooms;
using Unity.Rea.Hare.Session;
using Unity.Rea.Hare.Weapons;

namespace Unity.Rea.Hare.Demo
{
    /// <summary>
    /// U.HARE-T270: the <c>--tour</c> flag, a self-playing showcase to film. It walks the rooms the way
    /// <see cref="ScriptedRun"/> does (title, story, map, intro, a level, its results, the side scroll, the shaft, the
    /// garage) and loops, and while a ship is up it flies it through a virtual keyboard and mouse, so the bot's turns,
    /// boosts, shots and leaps go through the same HareControls bindings a player's do. The campaign it plays is saved
    /// to a throwaway file, never the player's. Esc quits; any other real key, click or gamepad button stops the
    /// tour and hands the game back.
    /// </summary>
    public sealed class TourRun : MonoBehaviour
    {
        public const string Flag = "--tour";

        [SerializeField] float titleSeconds = 6f;
        [SerializeField] float storySeconds = 10f;
        [SerializeField] float mapSeconds = 5f;
        [SerializeField] float introSeconds = 5f;
        [SerializeField] float levelSeconds = 100f;
        [SerializeField] float resultsSeconds = 6f;
        [SerializeField] float sideRoomSeconds = 15f;
        [SerializeField] float garageSeconds = 8f;
        [SerializeField] int minimumEnemies = 3;
        [SerializeField] float spawnDistance = 6f;

        const float RoomTimeout = 20f;

        Keyboard keyboard;
        Mouse mouse;
        Coroutine tour;
        bool piloting;
        EnemyBodyView target;
        float retargetAt, spawnAt, idleSince = -1f, nextWeaponAt, handBackArmedAt;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void KeepSavesApart()
        {
            if (!DemoBootstrap.HasCommandLineFlag(Flag)) return;
            CampaignStore.PathOverride = Path.Combine(Application.temporaryCachePath, "tour-campaign.json");
            if (File.Exists(CampaignStore.PathOverride)) File.Delete(CampaignStore.PathOverride);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Init()
        {
            if (!DemoBootstrap.HasCommandLineFlag(Flag)) return;
            if (FindAnyObjectByType<TourRun>() != null) return;
            var go = new GameObject("TourRun");
            DontDestroyOnLoad(go);
            go.AddComponent<TourRun>();
            KeepWindowed(RoomFlowDirector.Active);
        }

        // U.HARE-T273: the startup room's window_set_fullscreen(true) would take the launcher's 1920x1080 window
        // to the whole desktop, so the recording saw only a corner of it; the tour stays in the window it was given.
        static void KeepWindowed(RoomFlowDirector director)
        {
            if (director != null) director.SetFullscreen = _ => { };
        }

        void OnEnable()
        {
            keyboard = InputSystem.AddDevice<Keyboard>("TourKeyboard");
            mouse = InputSystem.AddDevice<Mouse>("TourMouse");
        }

        void OnDisable() => RemoveDevices();

        void Start()
        {
            handBackArmedAt = Time.unscaledTime + 5f;
            tour = StartCoroutine(Loop());
        }

        void RemoveDevices()
        {
            if (keyboard != null && keyboard.added) InputSystem.RemoveDevice(keyboard);
            if (mouse != null && mouse.added) InputSystem.RemoveDevice(mouse);
            keyboard = null;
            mouse = null;
        }

        void Update()
        {
            if (RealKeyPressed(out bool escape, out string by))
            {
                if (escape) { Application.Quit(); return; }
                if (Time.unscaledTime >= handBackArmedAt) { HandBack(by); return; }
            }
            if (keyboard == null) return;
            if (piloting) Pilot();
            else Send(default, default, false);
        }

        // Real devices only: the tour's own keyboard and mouse are skipped.
        bool RealKeyPressed(out bool escape, out string by)
        {
            escape = false;
            by = null;
            foreach (var device in InputSystem.devices)
            {
                if (device == keyboard || device == mouse) continue;
                by = device.name;
                if (device is Keyboard k && k.anyKey.wasPressedThisFrame)
                {
                    escape = k.escapeKey.wasPressedThisFrame;
                    return true;
                }
                if (device is Mouse m && (m.leftButton.wasPressedThisFrame || m.rightButton.wasPressedThisFrame)) return true;
                if (device is Gamepad g && (g.buttonSouth.wasPressedThisFrame || g.startButton.wasPressedThisFrame)) return true;
            }
            by = null;
            return false;
        }

        void HandBack(string by)
        {
            if (tour != null) StopCoroutine(tour);
            tour = null;
            piloting = false;
            RemoveDevices();
            if (RoomFlowDirector.Active != null) RoomFlowDirector.Active.SetFullscreen = value => Screen.fullScreen = value;
            Debug.Log("[Unity.Rea.Hare] Tour stopped: real input (" + by + ") took over.");
            enabled = false;
        }

        IEnumerator Loop()
        {
            float until = Time.realtimeSinceStartup + RoomTimeout;
            while (RoomFlowDirector.Active == null || RoomFlowDirector.Active.Flow.Current == null)
            {
                if (Time.realtimeSinceStartup > until) { Debug.LogError("[Unity.Rea.Hare] Tour: the room flow never started."); yield break; }
                yield return null;
            }
            var director = RoomFlowDirector.Active;
            KeepWindowed(director);
            yield return Settle(director, director.Flow.Current.Value);

            while (true)
            {
                yield return Visit(director, RoomId.Title, titleSeconds);
                director.ExecuteSession(new ChooseCampaign(RoomFlowDirector.Seat));
                yield return Visit(director, RoomId.Story, storySeconds);
                yield return Visit(director, RoomId.Map, mapSeconds);
                yield return Visit(director, RoomId.Intro, introSeconds);

                director.Execute(new GoToRoom(RoomFlowDirector.Seat, RoomId.GameScreen));
                yield return Settle(director, RoomId.GameScreen);
                piloting = true;
                yield return new WaitForSecondsRealtime(levelSeconds);
                piloting = false;
                Send(default, default, false);

                var arena = ArenaRoom.Active;
                if (arena != null && arena.Results == null) director.ExecuteSession(new CompleteLevel(RoomFlowDirector.Seat));
                yield return new WaitForSecondsRealtime(resultsSeconds);
                if (arena != null && arena.ContinueFromResults()) yield return new WaitForSecondsRealtime(3f);
                Gml.Paused = false;

                foreach (var room in new[] { RoomId.SideScroll, RoomId.Shaft })
                {
                    director.Execute(new GoToRoom(RoomFlowDirector.Seat, room));
                    yield return Settle(director, room);
                    piloting = true;
                    yield return new WaitForSecondsRealtime(sideRoomSeconds);
                    piloting = false;
                }
                yield return Visit(director, RoomId.Upgrade, garageSeconds);
            }
        }

        IEnumerator Visit(RoomFlowDirector director, RoomId room, float seconds)
        {
            director.Execute(new GoToRoom(RoomFlowDirector.Seat, room));
            yield return Settle(director, room);
            yield return new WaitForSecondsRealtime(seconds);
        }

        // ScriptedRun's wait: the flow at the room, its scene loaded and its fade done.
        static IEnumerator Settle(RoomFlowDirector director, RoomId room)
        {
            float until = Time.realtimeSinceStartup + RoomTimeout;
            string name = RoomList.GmlName(room);
            while (director.Flow.Current != room || SceneManager.GetActiveScene().name != name
                || (director.Flow.Fade != null && director.Flow.Fade.Mode != FadeMode.Off))
            {
                if (Time.realtimeSinceStartup > until) { Debug.LogWarning("[Unity.Rea.Hare] Tour: " + name + " never came up."); yield break; }
                yield return null;
            }
        }

        // Turns toward the nearest enemy, aims and fires at it, boosts in bursts, leaps off a perch, now and then
        // takes the next air weapon, and keeps a few enemies in the room to shoot.
        void Pilot()
        {
            var arena = ArenaRoom.Active;
            var ship = arena != null ? arena.Player : null;
            var cam = Camera.main;
            if (ship == null || cam == null || Gml.Paused) { Send(default, default, false); return; }

            float now = Time.unscaledTime;
            if (target == null || !target.isActiveAndEnabled || now >= retargetAt)
            {
                target = Nearest(ship.transform.position);
                retargetAt = now + 0.5f;
            }
            if (target == null && now >= spawnAt)
            {
                spawnAt = now + 4f;
                if (FindObjectsByType<EnemyBodyView>(FindObjectsSortMode.None).Length < minimumEnemies)
                {
                    float angle = UnityEngine.Random.Range(0f, 360f) * Mathf.Deg2Rad;
                    Vector2 at = arena.PlayerRoomPosition() + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * spawnDistance;
                    EnemyDirector.Execute(new SpawnEnemy(EnemyKind.Dagger, new Vec2(at.x, at.y)));
                }
            }

            Vector2 from = ship.transform.position;
            Vector2 aimAt = target != null ? (Vector2)target.transform.position
                : from + new Vector2(Mathf.Cos(ship.Direction * Mathf.Deg2Rad), Mathf.Sin(ship.Direction * Mathf.Deg2Rad)) * 4f;
            Vector2 offset = aimAt - from;
            float wanted = Mathf.Atan2(offset.y, offset.x) * Mathf.Rad2Deg;
            float turn = Mathf.DeltaAngle(ship.Direction, wanted);

            if (ship.State == PlayerFlightState.Idle) { if (idleSince < 0f) idleSince = now; }
            else idleSince = -1f;
            bool leap = idleSince >= 0f && now - idleSince > 1.5f && now - idleSince < 1.8f;
            bool boost = ship.State == PlayerFlightState.Moving && Mathf.Repeat(now, 4f) < 1.2f;
            bool nextWeapon = now >= nextWeaponAt;
            if (nextWeapon) nextWeaponAt = now + 15f;

            var keys = new System.Collections.Generic.List<Key>(4);
            if (ship.State == PlayerFlightState.Moving && Mathf.Abs(turn) > 10f) keys.Add(turn > 0f ? Key.A : Key.D);
            if (boost) keys.Add(Key.W);
            if (leap) keys.Add(Key.Space);
            if (nextWeapon) keys.Add(Key.E);

            Send(keys.ToArray(), cam.WorldToScreenPoint(aimAt), target != null);
        }

        static EnemyBodyView Nearest(Vector2 from)
        {
            EnemyBodyView best = null;
            float bestDistance = float.MaxValue;
            foreach (var enemy in FindObjectsByType<EnemyBodyView>(FindObjectsSortMode.None))
            {
                if (!enemy.isActiveAndEnabled) continue;
                float d = ((Vector2)enemy.transform.position - from).sqrMagnitude;
                if (d < bestDistance) { bestDistance = d; best = enemy; }
            }
            return best;
        }

        void Send(Key[] keys, Vector2 pointer, bool fire)
        {
            if (keyboard == null || mouse == null) return;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys ?? System.Array.Empty<Key>()));
            if (pointer == default) pointer = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            var state = new MouseState { position = pointer }.WithButton(MouseButton.Left, fire);
            InputSystem.QueueStateEvent(mouse, state);
        }
    }
}
