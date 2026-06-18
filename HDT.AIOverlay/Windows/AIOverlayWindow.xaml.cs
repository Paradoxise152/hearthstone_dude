using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using HDT.AIOverlay.Services;

namespace HDT.AIOverlay.Windows
{
    /// <summary>
    /// AI 覆盖层窗口 — 透明、可拖动、点击穿透（气泡区域除外）。
    /// </summary>
    public partial class AIOverlayWindow : Window
    {
        private readonly GameStateClient _gameClient;
        private AIService? _aiService;
        private readonly OverlayConfig _config;
        private bool _isDragging;
        private Point _dragStart;
        private Point _windowStart;
        private bool _isConnected;
        private int _lastAnalyzedTurn;
        private readonly string _logPath;

        public AIOverlayWindow()
        {
            InitializeComponent();

            _config = OverlayConfig.Load();

            // 初始化日志路径
            _logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "HearthstoneDeckTracker", "AIOverlay", "overlay.log");
            WriteLog("Overlay started");

            // 恢复上次位置
            Left = _config.Overlay.X;
            Top = _config.Overlay.Y;
            Opacity = _config.Overlay.Opacity;

            _gameClient = new GameStateClient(_config.BridgeUrl);
            WriteLog($"Bridge URL: {_config.BridgeUrl}");

            // 初始化 AI 服务（如果配置了 API Key）
            if (!string.IsNullOrEmpty(_config.AI.GetEffectiveApiKey()))
            {
                _aiService = new AIService(_config.AI);
                WriteLog("AI service initialized with API key");
            }
            else
            {
                WriteLog("WARNING: No API key configured");
            }

            // 设置字体大小
            ContentText.FontSize = _config.Overlay.FontSize;

            Loaded += OnLoaded;
        }

        private void WriteLog(string message)
        {
            try
            {
                var dir = Path.GetDirectoryName(_logPath);
                if (dir != null && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.AppendAllText(_logPath, $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            // 设置窗口穿透
            MakeClickThrough();

            // 启动事件轮询
            _ = StartEventPolling();

            // 启动连接状态检查
            _ = StartConnectionCheck();
        }

        #region 事件轮询

        private async Task StartEventPolling()
        {
            while (true)
            {
                try
                {
                    if (!_isConnected)
                    {
                        await Task.Delay(1000);
                        continue;
                    }

                    var events = await _gameClient.PollEventsAsync();

                    foreach (var evt in events)
                    {
                        await HandleGameEvent(evt);
                    }
                }
                catch (Exception ex)
                {
                    // 连接失败，静默重试
                    System.Diagnostics.Debug.WriteLine($"Event polling error: {ex.Message}");
                }

                await Task.Delay(500);
            }
        }

        private async Task HandleGameEvent(Services.GameEventDto evt)
        {
            switch (evt.Type)
            {
                case "turn_start":
                    await OnTurnStart();
                    break;
                case "choice_available":
                    await OnChoiceAvailable(evt.Data);
                    break;
            }
        }

        private async Task OnTurnStart()
        {
            WriteLog("turn_start event received");

            if (_aiService == null)
            {
                ShowMessage("⚠️ 未配置 API Key\n请在环境变量中设置 AI_API_KEY");
                return;
            }

            _lastAnalyzedTurn = 0; // 允许重新分析
            ShowLoading();

            try
            {
                var gameState = await _gameClient.GetGameStateAsync();
                WriteLog($"Got game state for turn start");
                var prompt = PromptBuilder.BuildTurnStartPrompt(gameState);
                var suggestion = await _aiService.GetSuggestionAsync(prompt);
                ShowSuggestion(suggestion);
            }
            catch (Exception ex)
            {
                WriteLog($"OnTurnStart error: {ex.Message}");
                ShowMessage($"❌ 获取建议失败：{ex.Message}");
            }
        }

        private async Task OnChoiceAvailable(object data)
        {
            if (_aiService == null)
            {
                ShowMessage("⚠️ 未配置 API Key");
                return;
            }

            ShowLoading();

            try
            {
                var gameState = await _gameClient.GetGameStateAsync();
                var prompt = PromptBuilder.BuildChoicePrompt(gameState, Newtonsoft.Json.Linq.JToken.FromObject(data));
                var suggestion = await _aiService.GetSuggestionAsync(prompt);
                ShowSuggestion(suggestion);
            }
            catch (Exception ex)
            {
                ShowMessage($"❌ 获取建议失败：{ex.Message}");
            }
        }

        #endregion

        #region 连接检查

        private async Task StartConnectionCheck()
        {
            var wasConnected = false;

            while (true)
            {
                try
                {
                    var nowConnected = await _gameClient.IsConnectedAsync();

                    if (nowConnected && !wasConnected)
                    {
                        // 新连接建立，主动查询游戏状态
                        wasConnected = true;
                        Dispatcher.Invoke(() =>
                        {
                            StatusText.Text = "● 已连接";
                            StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4CAF50"));
                        });

                        // 连接后立即查询状态，看是否已经在对局中
                        await CheckAndTriggerAnalysis();
                    }
                    else if (!nowConnected && wasConnected)
                    {
                        wasConnected = false;
                        Dispatcher.Invoke(() =>
                        {
                            StatusText.Text = "● 未连接";
                            StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F44336"));
                            ShowMessage("已断开与 HDT 的连接\n请确认 HDT 和 AI Bridge 插件已启用");
                        });
                    }
                    else if (nowConnected)
                    {
                        // 保持连接时也检查状态变化
                        await CheckAndTriggerAnalysis();
                    }
                }
                catch
                {
                    // 静默
                }

                await Task.Delay(3000);
            }
        }

        /// <summary>
        /// 检查游戏状态，如果已经在对局中则触发 AI 分析。
        /// 这是为了解决 Overlay 启动晚于对局开始的问题。
        /// </summary>
        private async Task CheckAndTriggerAnalysis()
        {
            try
            {
                var status = await _gameClient.GetStatusAsync();
                WriteLog($"Status check: Running={status.Running}, Turn={status.Turn}, IsPlayerTurn={status.IsPlayerTurn}, PendingEvents={status.PendingEvents}");

                if (status.Running && status.Turn > 0)
                {
                    // 避免重复分析同一个回合
                    if (status.Turn == _lastAnalyzedTurn)
                        return;

                    if (status.IsPlayerTurn)
                    {
                        _lastAnalyzedTurn = status.Turn;
                        WriteLog($"Triggering analysis for turn {status.Turn}");
                        ShowLoading();

                        var gameState = await _gameClient.GetGameStateAsync();
                        WriteLog($"Got game state, turnNumber={gameState["turnNumber"]}");

                        if (_aiService == null)
                        {
                            ShowMessage("⚠️ 未配置 API Key\n请在配置文件中设置 ApiKey");
                        }
                        else
                        {
                            var prompt = PromptBuilder.BuildTurnStartPrompt(gameState);
                            var suggestion = await _aiService.GetSuggestionAsync(prompt);
                            ShowSuggestion(suggestion);
                        }
                    }
                    else
                    {
                        _lastAnalyzedTurn = 0; // 对手回合时重置，等玩家回合再次触发
                        Dispatcher.Invoke(() =>
                        {
                            ContentText.Text = "对手回合中...";
                            ContentText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#888"));
                            FooterText.Text = $"当前回合: {status.Turn}";
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog($"CheckAndTriggerAnalysis error: {ex.Message}");
            }
        }

        #endregion

        #region UI 更新

        private void ShowLoading()
        {
            Dispatcher.Invoke(() =>
            {
                ContentText.Text = "⏳ AI 分析中...";
                ContentText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#888"));
                FooterText.Text = "";
            });
        }

        private void ShowSuggestion(string suggestion)
        {
            Dispatcher.Invoke(() =>
            {
                ContentText.Text = suggestion;
                ContentText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#D0D0E8"));
                FooterText.Text = $"更新于 {DateTime.Now:HH:mm:ss}";
            });
        }

        private void ShowMessage(string message)
        {
            Dispatcher.Invoke(() =>
            {
                ContentText.Text = message;
                ContentText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFA500"));
                FooterText.Text = "";
            });
        }

        #endregion

        #region 拖动逻辑

        private void DragHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isDragging = true;
            _dragStart = e.GetPosition(this);
            _windowStart = new Point(Left, Top);
            CaptureMouse();
        }

        private void DragHandle_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDragging) return;

            var currentPos = e.GetPosition(this);
            var offset = currentPos - _dragStart;
            Left = _windowStart.X + offset.X;
            Top = _windowStart.Y + offset.Y;
        }

        private void DragHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDragging)
            {
                _isDragging = false;
                ReleaseMouseCapture();

                // 保存位置
                _config.Overlay.X = Left;
                _config.Overlay.Y = Top;
                _config.Save();
            }
        }

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            // 旧版拖动，保留兼容
            _isDragging = true;
            _dragStart = e.GetPosition(this);
            _windowStart = new Point(Left, Top);
            CaptureMouse();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            // 阻止事件冒泡到 DragHandle
            Close();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_isDragging) return;

            var currentPos = e.GetPosition(this);
            var offset = currentPos - _dragStart;
            Left = _windowStart.X + offset.X;
            Top = _windowStart.Y + offset.Y;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (_isDragging)
            {
                _isDragging = false;
                ReleaseMouseCapture();

                // 保存位置
                _config.Overlay.X = Left;
                _config.Overlay.Y = Top;
                _config.Save();
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // 保存最终位置
            _config.Overlay.X = Left;
            _config.Overlay.Y = Top;
            _config.Save();
            base.OnClosing(e);
        }

        #endregion

        #region 窗口穿透

        private const int WsExTransparent = 0x00000020;
        private const int WsExNoActivate = 0x08000000;
        private const int GwlExStyle = -20;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        private void MakeClickThrough()
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            int exStyle = GetWindowLong(hwnd, GwlExStyle);
            // 只添加不激活样式，不添加穿透（通过 DragHandle 接收输入）
            SetWindowLong(hwnd, GwlExStyle, exStyle | WsExNoActivate);
        }

        #endregion
    }
}
