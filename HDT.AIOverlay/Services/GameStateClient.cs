using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace HDT.AIOverlay.Services
{
    /// <summary>
    /// HTTP 客户端，连接 HDT 的 AIBridge 插件。
    /// </summary>
    public class GameStateClient
    {
        private readonly HttpClient _httpClient;
        private readonly string _baseUrl;

        public GameStateClient(string baseUrl)
        {
            _baseUrl = baseUrl.TrimEnd('/');
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        }

        /// <summary>
        /// 获取当前游戏状态。
        /// </summary>
        public async Task<JObject> GetGameStateAsync()
        {
            var response = await _httpClient.GetAsync($"{_baseUrl}/api/game-state");
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync();
            return JsonConvert.DeserializeObject<JObject>(json) ?? new JObject();
        }

        /// <summary>
        /// 轮询事件（长轮询，最多等待 5 秒）。
        /// </summary>
        public async Task<List<GameEventDto>> PollEventsAsync()
        {
            var response = await _httpClient.GetAsync($"{_baseUrl}/api/events");
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync();
            return JsonConvert.DeserializeObject<List<GameEventDto>>(json) ?? new List<GameEventDto>();
        }

        /// <summary>
        /// 获取插件状态（快速检查连接）。
        /// </summary>
        public async Task<StatusDto> GetStatusAsync()
        {
            var response = await _httpClient.GetAsync($"{_baseUrl}/api/status");
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync();
            return JsonConvert.DeserializeObject<StatusDto>(json) ?? new StatusDto();
        }

        /// <summary>
        /// 检查是否可以连接到插件。
        /// </summary>
        public async Task<bool> IsConnectedAsync()
        {
            try
            {
                var status = await GetStatusAsync();
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public class GameEventDto
    {
        public string Type { get; set; } = "";
        public DateTime Timestamp { get; set; }
        public JToken Data { get; set; } = new JObject();
    }

    public class StatusDto
    {
        public bool Running { get; set; }
        public int Turn { get; set; }
        public bool IsPlayerTurn { get; set; }
        public int PendingEvents { get; set; }
    }
}
