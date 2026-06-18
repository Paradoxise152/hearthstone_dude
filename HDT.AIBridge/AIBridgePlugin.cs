using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Controls;
using Hearthstone_Deck_Tracker;
using Hearthstone_Deck_Tracker.Hearthstone;
using Hearthstone_Deck_Tracker.Hearthstone.Entities;
using Hearthstone_Deck_Tracker.Plugins;
using HearthDb.Enums;
using Newtonsoft.Json;

namespace HDT.AIBridge
{
    /// <summary>
    /// AIBridge 插件 — 从 Core.Game 读取已处理的游戏状态，通过 HTTP API 提供给 AI Overlay。
    /// 完全不读 Power.log，所有数据来自 HDT 已处理的 Core.Game 对象。
    /// </summary>
    public class AIBridgePlugin : IPlugin
    {
        public string Name => "AI Bridge";
        public string Description => "Provides game state data to AI Assistant overlay via HTTP API.";
        public string ButtonText => "Start AI Overlay";
        public string Author => "AI Assistant";
        public Version Version => new Version(1, 0, 0);
        public MenuItem MenuItem => null; // 不添加菜单项

        private HttpListener? _server;
        private int _lastTurnNumber;
        private bool _lastIsPlayerTurn;
        private int _lastChoiceCount;
        private bool _gameStateInitialized;
        private readonly List<GameEvent> _pendingEvents = new();
        private readonly object _eventLock = new();

        // 当前对局快照，避免重复序列化
        private string? _cachedGameStateJson;
        private int _lastCachedTurn;

        // 配置
        private BridgeConfig _config = BridgeConfig.Load();

        public void OnLoad()
        {
            StartHttpServer();
        }

        public void OnUnload()
        {
            StopHttpServer();
        }

        public void OnButtonPress()
        {
            // 启动 AIOverlay 进程
            try
            {
                var overlayPath = Path.Combine(
                    Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location) ?? "",
                    "HDT.AIOverlay.exe");
                if (File.Exists(overlayPath))
                {
                    System.Diagnostics.Process.Start(overlayPath);
                }
                else
                {
                    // 尝试从开发目录启动
                    var devPath = Path.GetFullPath(Path.Combine(
                        Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location) ?? "",
                        @"..\..\..\..\HDT.AIOverlay\bin\x86\Debug\HDT.AIOverlay.exe"));
                    if (File.Exists(devPath))
                    {
                        System.Diagnostics.Process.Start(devPath);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error($"Failed to start AIOverlay: {ex.Message}");
            }
        }

        public void OnUpdate()
        {
            if (!Core.Initialized || !Core.Game.IsRunning || !Core.Game.SetupDone)
            {
                if (_gameStateInitialized)
                {
                    Log.Info($"Game state reset: Initialized={Core.Initialized}, Running={Core.Game.IsRunning}, SetupDone={Core.Game.SetupDone}");
                    _gameStateInitialized = false;
                }
                return;
            }

            if (!Core.Game.IsMulliganDone)
            {
                if (_gameStateInitialized)
                {
                    Log.Info("Game state reset: Mulligan not done");
                    _gameStateInitialized = false;
                }
                return;
            }

            var game = Core.Game;
            int currentTurn = game.GetTurnNumber();
            bool isPlayerTurn = game.PlayerEntity?.GetTag(GameTag.CURRENT_PLAYER) == 1;

            // 首次检测到游戏开始
            if (!_gameStateInitialized)
            {
                _gameStateInitialized = true;
                Log.Info($"Game started. Turn={currentTurn}, IsPlayerTurn={isPlayerTurn}");
            }

            // 检测回合变化
            if (currentTurn > 0 && currentTurn != _lastTurnNumber)
            {
                Log.Info($"Turn changed: {_lastTurnNumber} -> {currentTurn}, IsPlayerTurn={isPlayerTurn}");
                if (isPlayerTurn)
                {
                    Log.Info($"Player turn started, turn number: {currentTurn}");
                    AddEvent("turn_start", new { turnNumber = currentTurn });
                    _cachedGameStateJson = null;
                }
                _lastTurnNumber = currentTurn;
            }

            _lastIsPlayerTurn = isPlayerTurn;

            // 检测 Choice 出现
            if (isPlayerTurn && _gameStateInitialized)
            {
                int currentChoiceCount = CountActiveChoices(game);

                if (currentChoiceCount > 0 && _lastChoiceCount == 0)
                {
                    var choices = DetectActiveChoices(game);
                    Log.Info($"Choice detected: {currentChoiceCount} options");
                    AddEvent("choice_available", choices);
                    _cachedGameStateJson = null;
                }

                if (currentChoiceCount == 0 && _lastChoiceCount > 0)
                {
                    Log.Info("Choice completed");
                    AddEvent("choice_completed", new { });
                }

                _lastChoiceCount = currentChoiceCount;
            }
            else
            {
                _lastChoiceCount = 0;
            }

            // 更新缓存
            if (_cachedGameStateJson == null || currentTurn != _lastCachedTurn)
            {
                _cachedGameStateJson = SerializeGameState(game);
                _lastCachedTurn = currentTurn;
            }
        }

        #region HTTP Server

        private void StartHttpServer()
        {
            var baseUrl = $"http://localhost:{_config.Port}/";
            _server = new HttpListener();
            _server.Prefixes.Add(baseUrl);

            try
            {
                _server.Start();
                Log.Info($"AI Bridge HTTP server started at {baseUrl}");
                _ = Task.Run(HandleRequests);
            }
            catch (Exception ex)
            {
                Log.Error($"Failed to start AI Bridge HTTP server: {ex.Message}");
            }
        }

        private void StopHttpServer()
        {
            _server?.Stop();
            _server?.Close();
        }

        private async Task HandleRequests()
        {
            while (_server?.IsListening == true)
            {
                try
                {
                    var context = await _server.GetContextAsync();
                    _ = Task.Run(() => ProcessRequest(context));
                }
                catch (HttpListenerException)
                {
                    // 服务器关闭时的正常异常
                }
                catch (Exception ex)
                {
                    Log.Error($"HTTP server error: {ex.Message}");
                }
            }
        }

        private async Task ProcessRequest(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;

            try
            {
                // CORS headers
                response.Headers.Add("Access-Control-Allow-Origin", "*");
                response.Headers.Add("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
                response.Headers.Add("Access-Control-Allow-Headers", "Content-Type");

                if (request.HttpMethod == "OPTIONS")
                {
                    response.StatusCode = 200;
                    response.Close();
                    return;
                }

                var path = request.Url?.AbsolutePath ?? "/";

                if (path == "/api/game-state" && request.HttpMethod == "GET")
                {
                    await SendJson(response, 200, _cachedGameStateJson ?? "{}");
                }
                else if (path == "/api/events" && request.HttpMethod == "GET")
                {
                    await SendEvents(response);
                }
                else if (path == "/api/status" && request.HttpMethod == "GET")
                {
                    var status = new
                    {
                        running = _gameStateInitialized,
                        turn = _lastTurnNumber,
                        isPlayerTurn = _lastIsPlayerTurn,
                        pendingEvents = GetPendingEvents().Count
                    };
                    await SendJson(response, 200, JsonConvert.SerializeObject(status));
                }
                else
                {
                    response.StatusCode = 404;
                    response.Close();
                }
            }
            catch (Exception ex)
            {
                Log.Error($"Request processing error: {ex.Message}");
                try
                {
                    response.StatusCode = 500;
                    response.Close();
                }
                catch { }
            }
        }

        private async Task SendJson(HttpListenerResponse response, int statusCode, string json)
        {
            response.StatusCode = statusCode;
            response.ContentType = "application/json; charset=utf-8";
            var buffer = Encoding.UTF8.GetBytes(json);
            response.ContentLength64 = buffer.Length;
            await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
            response.Close();
        }

        private async Task SendEvents(HttpListenerResponse response)
        {
            // 长轮询：等待事件出现或超时
            var startTime = DateTime.UtcNow;
            var timeout = TimeSpan.FromSeconds(5);

            while (GetPendingEvents().Count == 0 && DateTime.UtcNow - startTime < timeout)
            {
                await Task.Delay(100);
            }

            var events = GetPendingEvents();
            await SendJson(response, 200, JsonConvert.SerializeObject(events));
        }

        #endregion

        #region Event Management

        private void AddEvent(string type, object data)
        {
            lock (_eventLock)
            {
                _pendingEvents.Add(new GameEvent
                {
                    Type = type,
                    Timestamp = DateTime.UtcNow,
                    Data = data
                });
            }
        }

        private List<GameEvent> GetPendingEvents()
        {
            lock (_eventLock)
            {
                var events = _pendingEvents.ToList();
                _pendingEvents.Clear();
                return events;
            }
        }

        #endregion

        #region Choice Detection

        private int CountActiveChoices(GameV2 game)
        {
            // 查找属于我方的、在 SETASIDE 区域且有 CardId 的 Entity
            return game.Entities.Values.Count(e =>
                e.IsInSetAside
                && e.HasCardId
                && e.IsControlledBy(game.Player.Id));
        }

        private object DetectActiveChoices(GameV2 game)
        {
            var choiceEntities = game.Entities.Values
                .Where(e => e.IsInSetAside
                         && e.HasCardId
                         && e.IsControlledBy(game.Player.Id))
                .ToList();

            return new
            {
                count = choiceEntities.Count,
                options = choiceEntities.Select(e => new
                {
                    cardId = e.CardId,
                    name = e.Card?.Name,
                    cost = e.Cost,
                    attack = e.Attack,
                    health = e.Health,
                    cardType = e.IsSpell ? "SPELL" : e.IsMinion ? "MINION" : e.IsWeapon ? "WEAPON" : "OTHER",
                }).ToList()
            };
        }

        #endregion

        #region Game State Serialization

        private string SerializeGameState(GameV2 game)
        {
            var state = new
            {
                turnNumber = game.GetTurnNumber(),
                isPlayerTurn = game.PlayerEntity?.GetTag(GameTag.CURRENT_PLAYER) == 1,
                gameMode = game.CurrentMode.ToString(),
                formatType = game.CurrentFormatType.ToString(),
                player = BuildPlayerState(game.Player, game.PlayerEntity),
                opponent = BuildOpponentState(game.Opponent, game.OpponentEntity),
            };

            return JsonConvert.SerializeObject(state);
        }

        private object BuildPlayerState(Player player, Entity? playerEntity)
        {
            // 当前法力 = RESOURCES + TEMP_RESOURCES - RESOURCES_USED
            var currentMana = Math.Max(0,
                (playerEntity?.GetTag(GameTag.RESOURCES) ?? 0)
                + (playerEntity?.GetTag(GameTag.TEMP_RESOURCES) ?? 0)
                - (playerEntity?.GetTag(GameTag.RESOURCES_USED) ?? 0));

            // 武器是 Board 上的 Weapon 类型 Entity
            var weaponEntity = player.Board.FirstOrDefault(e => e.IsWeapon);

            // 生命 = HEALTH - DAMAGE（Entity.Health 属性已处理）
            int GetPlayerHealth()
            {
                var hero = player.Hero;
                if (hero != null)
                    return hero.Health; // Health = GetTag(HEALTH) - GetTag(DAMAGE)
                return playerEntity?.GetTag(GameTag.HEALTH) - playerEntity?.GetTag(GameTag.DAMAGE) ?? 30;
            }

            int GetPlayerMaxHealth()
            {
                var hero = player.Hero;
                return hero?.GetTag(GameTag.HEALTH) ?? playerEntity?.GetTag(GameTag.HEALTH) ?? 30;
            }

            return new
            {
                name = player.Name,
                heroCardId = player.Hero?.CardId,
                health = GetPlayerHealth(),
                maxHealth = GetPlayerMaxHealth(),
                armor = playerEntity?.GetTag(GameTag.ARMOR) ?? 0,
                mana = currentMana,
                maxMana = player.MaxMana,
                hand = player.Hand.Select(e => new
                {
                    cardId = e.CardId,
                    name = e.Card?.LocalizedName,
                    cost = e.Cost,
                    attack = e.Attack,
                    health = e.Health,
                    cardText = e.Card?.Text,
                    cardType = e.IsSpell ? "SPELL" : e.IsMinion ? "MINION" : e.IsWeapon ? "WEAPON" : e.IsLocation ? "LOCATION" : "OTHER",
                }).ToList(),
                board = player.Board.Where(e => !e.IsWeapon && !e.IsHero).Select(e => new
                {
                    cardId = e.CardId,
                    name = e.Card?.LocalizedName,
                    attack = e.Attack,
                    health = e.Health,
                    canAttack = e.HasTag(GameTag.ATK) && e.GetTag(GameTag.ATK) > 0
                               && !e.HasTag(GameTag.EXHAUSTED) && !e.HasTag(GameTag.FREEZE)
                               && !e.HasTag(GameTag.CANT_ATTACK),
                    hasTaunt = e.HasTag(GameTag.TAUNT),
                    hasDivineShield = e.HasTag(GameTag.DIVINE_SHIELD),
                    hasStealth = e.HasTag(GameTag.STEALTH),
                    hasWindfury = e.HasTag(GameTag.WINDFURY),
                    hasReborn = e.HasTag(GameTag.REBORN),
                    numTurnsInPlay = e.GetTag(GameTag.NUM_TURNS_IN_PLAY),
                    cardText = e.Card?.Text,
                }).ToList(),
                handCount = player.HandCount,
                deckCount = player.DeckCount,
                fatigue = player.Fatigue,
                secretCount = player.SecretZone.Count(),
                weapon = weaponEntity != null ? new
                {
                    cardId = weaponEntity.CardId,
                    name = weaponEntity.Card?.LocalizedName,
                    attack = weaponEntity.GetTag(GameTag.ATK),
                    durability = weaponEntity.Health,
                    maxDurability = weaponEntity.GetTag(GameTag.HEALTH),
                } : null,
                heroPower = player.Board.FirstOrDefault(e => e.IsHeroPower) is var hp && hp != null ? new
                {
                    cardId = hp.CardId,
                    name = hp.Card?.LocalizedName,
                    cost = hp.Cost,
                } : null,
            };
        }

        private object BuildOpponentState(Player opponent, Entity? opponentEntity)
        {
            // 生命 = HEALTH - DAMAGE（Entity.Health 属性已处理）
            int GetOpponentHealth()
            {
                var hero = opponent.Hero;
                if (hero != null)
                    return hero.Health;
                return opponentEntity?.GetTag(GameTag.HEALTH) - opponentEntity?.GetTag(GameTag.DAMAGE) ?? 30;
            }

            int GetOpponentMaxHealth()
            {
                var hero = opponent.Hero;
                return hero?.GetTag(GameTag.HEALTH) ?? opponentEntity?.GetTag(GameTag.HEALTH) ?? 30;
            }

            return new
            {
                name = opponent.Name,
                heroCardId = opponent.Hero?.CardId,
                health = GetOpponentHealth(),
                maxHealth = GetOpponentMaxHealth(),
                armor = opponentEntity?.GetTag(GameTag.ARMOR) ?? 0,
                maxMana = opponent.MaxMana,
                handCount = opponent.HandCount,
                deckCount = opponent.DeckCount,
                fatigue = opponent.Fatigue,
                secretCount = opponent.SecretZone.Count(),
                board = opponent.Board.Where(e => !e.IsWeapon && !e.IsHero).Select(e => new
                {
                    cardId = e.CardId,
                    name = e.Card?.LocalizedName,
                    attack = e.Attack,
                    health = e.Health,
                    hasTaunt = e.HasTag(GameTag.TAUNT),
                    hasDivineShield = e.HasTag(GameTag.DIVINE_SHIELD),
                    hasStealth = e.HasTag(GameTag.STEALTH),
                    hasReborn = e.HasTag(GameTag.REBORN),
                    cardText = e.Card?.Text,
                }).ToList(),
                corpsesLeft = opponent.CorpsesLeft,
                heroPower = opponent.Board.FirstOrDefault(e => e.IsHeroPower) is var hp && hp != null ? new
                {
                    cardId = hp.CardId,
                    name = hp.Card?.LocalizedName,
                    cost = hp.Cost,
                } : null,
            };
        }

        #endregion
    }

    /// <summary>
    /// 游戏事件，通过 HTTP API 推送给 Overlay。
    /// </summary>
    public class GameEvent
    {
        public string Type { get; set; } = "";
        public DateTime Timestamp { get; set; }
        public object Data { get; set; } = new();
    }

    /// <summary>
    /// Bridge 配置。
    /// 配置文件位于 %AppData%\HearthstoneDeckTracker\AIOverlay\bridge-config.json
    /// </summary>
    public class BridgeConfig
    {
        private static readonly string ConfigPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "HearthstoneDeckTracker", "AIOverlay", "bridge-config.json");

        /// <summary>
        /// HTTP 服务器端口，默认 16879。
        /// 如果修改，需要同步修改 Overlay 的 BridgeUrl。
        /// </summary>
        public int Port { get; set; } = 16879;

        public static BridgeConfig Load()
        {
            if (File.Exists(ConfigPath))
            {
                try
                {
                    var json = File.ReadAllText(ConfigPath);
                    return JsonConvert.DeserializeObject<BridgeConfig>(json) ?? new BridgeConfig();
                }
                catch
                {
                    return new BridgeConfig();
                }
            }
            return new BridgeConfig();
        }

        public void Save()
        {
            try
            {
                var dir = Path.GetDirectoryName(ConfigPath);
                if (dir != null && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var json = JsonConvert.SerializeObject(this, Formatting.Indented);
                File.WriteAllText(ConfigPath, json);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save bridge config: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// 日志工具，同时写入 HDT 日志和独立日志文件（方便调试）。
    /// </summary>
    internal static class Log
    {
        private static readonly string LogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "HearthstoneDeckTracker", "AIOverlay", "bridge.log");

        private static void WriteToFile(string level, string message)
        {
            try
            {
                var dir = Path.GetDirectoryName(LogPath);
                if (dir != null && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        public static void Info(string message)
        {
            Hearthstone_Deck_Tracker.Utility.Logging.Log.Info(message, "AI Bridge");
            WriteToFile("INFO", message);
        }

        public static void Error(string message)
        {
            Hearthstone_Deck_Tracker.Utility.Logging.Log.Error(message, "AI Bridge");
            WriteToFile("ERROR", message);
        }
    }
}
