using System;
using System.IO;
using Newtonsoft.Json;

namespace HDT.AIOverlay.Services
{
    /// <summary>
    /// 覆盖层配置，存储窗口位置和 AI 设置。
    /// 配置文件位于 %AppData%\HearthstoneDeckTracker\AIOverlay\config.json
    /// 敏感信息（API Key）通过环境变量 AI_API_KEY 覆盖。
    /// </summary>
    public class OverlayConfig
    {
        private static readonly string ConfigPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "HearthstoneDeckTracker", "AIOverlay", "config.json");

        public string BridgeUrl { get; set; } = "http://localhost:16879";

        public AIConfig AI { get; set; } = new AIConfig();

        public OverlayConfigData Overlay { get; set; } = new OverlayConfigData();

        public string Language { get; set; } = "zh-CN";

        public class AIConfig
        {
            public string ApiKey { get; set; } = "";
            public string BaseUrl { get; set; } = "https://api.openai.com/v1";
            public string Model { get; set; } = "gpt-4o-mini";
            public double Temperature { get; set; } = 0.3;
            public int MaxTokens { get; set; } = 500;

            /// <summary>
            /// 获取实际的 API Key，优先使用环境变量。
            /// </summary>
            public string GetEffectiveApiKey()
            {
                var envKey = Environment.GetEnvironmentVariable("AI_API_KEY");
                return string.IsNullOrEmpty(envKey) ? ApiKey : envKey;
            }
        }

        public class OverlayConfigData
        {
            public double X { get; set; } = 800;
            public double Y { get; set; } = 300;
            public double Opacity { get; set; } = 0.9;
            public int FontSize { get; set; } = 13;
        }

        public static OverlayConfig Load()
        {
            if (File.Exists(ConfigPath))
            {
                try
                {
                    var json = File.ReadAllText(ConfigPath);
                    return JsonConvert.DeserializeObject<OverlayConfig>(json) ?? new OverlayConfig();
                }
                catch
                {
                    return new OverlayConfig();
                }
            }
            return new OverlayConfig();
        }

        public void Save()
        {
            try
            {
                var dir = Path.GetDirectoryName(ConfigPath);
                if (dir != null && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                // 保存时不存储环境变量中的 API Key
                var json = JsonConvert.SerializeObject(this, Formatting.Indented);
                File.WriteAllText(ConfigPath, json);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save config: {ex.Message}");
            }
        }
    }
}
