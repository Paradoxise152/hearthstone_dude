using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace HDT.AIOverlay.Services
{
    /// <summary>
    /// AI 服务，调用 OpenAI 兼容的 API 获取出牌建议。
    /// </summary>
    public class AIService
    {
        private readonly HttpClient _httpClient;
        private readonly OverlayConfig.AIConfig _config;
        private readonly string _systemPrompt;

        public AIService(OverlayConfig.AIConfig config)
        {
            _config = config;
            var baseUrl = config.BaseUrl.TrimEnd('/');
            _httpClient = new HttpClient { BaseAddress = new Uri(baseUrl + "/"), Timeout = TimeSpan.FromSeconds(15) };
            _httpClient.DefaultRequestHeaders.Add("Authorization", $"Bearer {config.GetEffectiveApiKey()}");

            _systemPrompt = PromptTemplates.SystemPrompt;
        }

        public async Task<string> GetSuggestionAsync(string userPrompt)
        {
            var requestBody = new
            {
                model = _config.Model,
                messages = new[]
                {
                    new { role = "system", content = _systemPrompt },
                    new { role = "user", content = userPrompt }
                },
                temperature = _config.Temperature,
                max_tokens = _config.MaxTokens
            };

            var json = JsonConvert.SerializeObject(requestBody);
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            var requestUrl = new Uri(_httpClient.BaseAddress!, "chat/completions");
            System.Diagnostics.Debug.WriteLine($"[AI] POST {requestUrl} model={_config.Model}");

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.PostAsync("chat/completions", content);
            }
            catch (HttpRequestException ex)
            {
                return $"AI request failed: {ex.Message}";
            }

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync();
                return $"AI request failed ({(int)response.StatusCode})\nURL: {requestUrl}\nResponse: {Truncate(errorBody, 200)}";
            }

            var responseJson = await response.Content.ReadAsStringAsync();
            var result = JsonConvert.DeserializeObject<JObject>(responseJson);

            var choice = result?["choices"]?.FirstOrDefault();
            var message = choice?["message"]?["content"]?.ToString();

            return string.IsNullOrEmpty(message) ? "AI response parse failed" : message;
        }

        private static string Truncate(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + "...";
    }

    /// <summary>
    /// Prompt 模板和构建逻辑。
    /// </summary>
    public static class PromptBuilder
    {
        /// <summary>
        /// 构建回合开始的用户提示词。
        /// </summary>
        public static string BuildTurnStartPrompt(JObject gameState)
        {
            var playerToken = gameState["player"];
            var opponentToken = gameState["opponent"];

            var player = playerToken is JObject ? (JObject)playerToken : new JObject();
            var opponent = opponentToken is JObject ? (JObject)opponentToken : new JObject();

            var turnNumber = GetInt(gameState, "turnNumber", 0);
            var isPlayerTurn = gameState["isPlayerTurn"]?.Value<bool>() ?? false;
            var gameMode = gameState["gameMode"]?.ToString() ?? "未知";
            var formatType = gameState["formatType"]?.ToString() ?? "未知";

            var sb = new StringBuilder();
            sb.AppendLine("[对局信息]");
            sb.AppendLine($"回合数：{turnNumber}");
            sb.AppendLine($"当前：{(isPlayerTurn ? "我方回合" : "对方回合")}");
            sb.AppendLine($"模式：{gameMode}，赛制：{formatType}");
            sb.AppendLine();

            // === 我方状态 ===
            sb.AppendLine("[我方]");
            sb.AppendLine($"生命 {GetInt(player, "health", 30)} / 护甲 {GetInt(player, "armor", 0)}");
            sb.AppendLine($"法力 {GetInt(player, "mana", 0)}/{GetInt(player, "maxMana", 0)}");

            // 手牌（带序号 + 卡牌描述）
            var hand = GetArray(player, "hand");
            if (hand.Count > 0)
            {
                sb.AppendLine($"手牌 {GetInt(player, "handCount", 0)}张：");
                for (int i = 0; i < hand.Count; i++)
                {
                    var card = hand[i];
                    var name = GetString(card, "name") ?? GetString(card, "cardId") ?? "?";
                    var cost = GetInt(card, "cost", 0);
                    var cardText = GetString(card, "cardText");
                    var cardType = GetString(card, "cardType");
                    sb.Append($"  {i + 1}. [{name}]（{cost}费");
                    if (!string.IsNullOrEmpty(cardText))
                        sb.Append($"，效果：{cardText}");
                    sb.AppendLine("）");
                }
            }
            else
            {
                sb.AppendLine("手牌：无");
            }

            // 场面（带卡牌描述）
            var board = GetArray(player, "board");
            if (board.Count > 0)
            {
                sb.AppendLine($"场面 {board.Count}个随从：");
                for (int i = 0; i < board.Count; i++)
                {
                    var minion = board[i];
                    var name = GetString(minion, "name") ?? GetString(minion, "cardId") ?? "?";
                    var attack = GetInt(minion, "attack", 0);
                    var health = GetInt(minion, "health", 0);
                    var canAttack = minion["canAttack"]?.Value<bool>() ?? false;
                    var keywords = GetKeywords(minion);
                    var cardText = GetString(minion, "cardText");
                    sb.Append($"  {i + 1}. [{name}]（{attack}/{health}，{(canAttack ? "可攻击" : "不可攻击")}{(string.IsNullOrEmpty(keywords) ? "" : $"，{keywords}")}");
                    if (!string.IsNullOrEmpty(cardText))
                        sb.Append($"，效果：{cardText}");
                    sb.AppendLine("）");
                }
            }
            else
            {
                sb.AppendLine("场面：无");
            }

            // 武器
            var weapon = player["weapon"];
            if (weapon is JObject weaponObj)
            {
                var wName = GetString(weaponObj, "name") ?? GetString(weaponObj, "cardId") ?? "?";
                var wAtk = GetInt(weaponObj, "attack", 0);
                var wDur = GetInt(weaponObj, "durability", 0);
                var wMax = GetInt(weaponObj, "maxDurability", wDur);
                sb.AppendLine($"武器 [{wName}]（{wAtk}攻，耐久 {wDur}/{wMax}）");
            }

            // 英雄技能
            var heroPower = player["heroPower"];
            if (heroPower is JObject hpObj)
            {
                var hpName = GetString(hpObj, "name") ?? GetString(hpObj, "cardId") ?? "?";
                var hpCost = GetInt(hpObj, "cost", 0);
                sb.AppendLine($"英雄技能 [{hpName}]（{hpCost}费）");
            }

            sb.AppendLine($"牌库剩余 {GetInt(player, "deckCount", 0)}张");
            var fatigue = GetInt(player, "fatigue", 0);
            if (fatigue > 0) sb.AppendLine($"疲劳 {fatigue}");
            var secretCount = GetInt(player, "secretCount", 0);
            if (secretCount > 0)
                sb.AppendLine($"奥秘 {secretCount}个");

            sb.AppendLine();

            // === 对手状态 ===
            sb.AppendLine("[对手]");
            sb.AppendLine($"生命 {GetInt(opponent, "health", 30)} / 护甲 {GetInt(opponent, "armor", 0)}");
            sb.AppendLine($"法力上限 {GetInt(opponent, "maxMana", 0)}");
            sb.AppendLine($"手牌 {GetInt(opponent, "handCount", 0)}张");

            var oppBoard = GetArray(opponent, "board");
            if (oppBoard.Count > 0)
            {
                sb.AppendLine($"场面 {oppBoard.Count}个随从：");
                for (int i = 0; i < oppBoard.Count; i++)
                {
                    var minion = oppBoard[i];
                    var name = GetString(minion, "name") ?? GetString(minion, "cardId") ?? "?";
                    var attack = GetInt(minion, "attack", 0);
                    var health = GetInt(minion, "health", 0);
                    var keywords = GetKeywords(minion);
                    var cardText = GetString(minion, "cardText");
                    sb.Append($"  {i + 1}. [{name}]（{attack}/{health}{(string.IsNullOrEmpty(keywords) ? "" : $"，{keywords}")}");
                    if (!string.IsNullOrEmpty(cardText))
                        sb.Append($"，效果：{cardText}");
                    sb.AppendLine("）");
                }
            }
            else
            {
                sb.AppendLine("场面：无");
            }

            sb.AppendLine($"牌库剩余 {GetInt(opponent, "deckCount", 0)}张");
            var oppFatigue = GetInt(opponent, "fatigue", 0);
            if (oppFatigue > 0) sb.AppendLine($"疲劳 {oppFatigue}");
            var oppSecretCount = GetInt(opponent, "secretCount", 0);
            if (oppSecretCount > 0)
                sb.AppendLine($"奥秘 {oppSecretCount}个");

            sb.AppendLine();
            sb.AppendLine("请给出本回合的出牌建议（只输出操作步骤）。");

            return sb.ToString();
        }

        /// <summary>
        /// 构建发现/抉择的用户提示词。
        /// </summary>
        public static string BuildChoicePrompt(JObject gameState, JToken choiceData)
        {
            var basePrompt = BuildTurnStartPrompt(gameState);
            var options = GetArray(choiceData is JObject ? (JObject)choiceData : new JObject(), "options");
            var count = choiceData is JObject cho ? GetInt(cho, "count", 0) : 0;

            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("[发现/抉择]");
            sb.AppendLine($"可选 {count} 个选项：");

            for (int i = 0; i < options.Count; i++)
            {
                var option = options[i];
                var name = GetString(option, "name") ?? GetString(option, "cardId") ?? "?";
                var cost = GetInt(option, "cost", 0);
                var cardType = GetString(option, "cardType") ?? "未知";
                var attack = option["attack"]?.Value<int>();
                var health = option["health"]?.Value<int>();

                sb.Append($"  {i + 1}. [{name}]（{cost}费，{cardType}");
                if (attack.HasValue && health.HasValue)
                    sb.Append($"，{attack.Value}/{health.Value}");
                sb.AppendLine("）");
            }

            sb.AppendLine();
            sb.AppendLine("请分析每个选项的优劣，并给出推荐选择。");

            return basePrompt + sb.ToString();
        }

        private static JArray GetArray(JObject obj, string key)
        {
            var token = obj[key];
            if (token is JArray arr)
                return arr;
            return new JArray();
        }

        private static int GetInt(JToken token, string key, int defaultValue = 0)
        {
            var val = token[key];
            if (val == null) return defaultValue;
            try { return val.Value<int>(); }
            catch { return defaultValue; }
        }

        private static string GetString(JToken token, string key)
        {
            var val = token[key];
            if (val == null) return null;
            try { return val.ToString(); }
            catch { return null; }
        }

        private static string GetKeywords(JToken minion)
        {
            var keywords = new System.Collections.Generic.List<string>();
            if (minion["hasTaunt"]?.Value<bool>() == true) keywords.Add("嘲讽");
            if (minion["hasDivineShield"]?.Value<bool>() == true) keywords.Add("圣盾");
            if (minion["hasStealth"]?.Value<bool>() == true) keywords.Add("潜行");
            if (minion["hasWindfury"]?.Value<bool>() == true) keywords.Add("风怒");
            if (minion["hasReborn"]?.Value<bool>() == true) keywords.Add("复生");
            return string.Join("、", keywords);
        }
    }

    /// <summary>
    /// Prompt 模板常量。
    /// </summary>
    public static class PromptTemplates
    {
        public const string SystemPrompt = @"你是专业的炉石传说AI助手。你的任务是根据对局信息给出简洁的出牌建议。

思考规则（内部推理，不要输出思考过程）：
1. 评估威胁：场面压力、对手下回合可能做什么、奥秘可能触发
2. 确定优先级：生存 > 解场 > 铺场 > 过牌 > 打脸
3. 计算交换：攻击哪个随从最赚，考虑圣盾/复生/潜行
4. 预判对手：对手可能的手牌和反应
5. 制定步骤：明确出牌顺序和目标

重要游戏规则（必须遵守）：
- 潜行的随从不能被选中为目标，也不能被攻击
- 圣盾免疫一次伤害，免疫后消失
- 嘲讽随从必须先被击杀才能攻击其他随从
- 风怒每回合可攻击两次
- 复生死亡后以1点生命值复活
- 冰冻或刚召唤的随从当回合不能攻击
- 奥秘是延迟触发效果，当前回合不要假设已生效
- 亡语、战吼、法术迸发等关键词有严格触发时机，严格按照卡牌描述理解
- 带有下回合开始时、当...时等字眼的效果是延迟触发，需要等待条件满足
- 如果某个随从有潜行，绝对不能建议攻击它或把它作为法术目标

输出要求（严格遵守）：
1. 只输出具体的游戏内操作步骤，用序号列出
2. 不要输出任何分析、理由、威胁评估等思考过程
3. 不要使用任何markdown符号
4. 卡牌名称用[]括起来
5. 每条操作一句话，简洁明了
6. 如果是发现/抉择场景，给出推荐选择即可，简短说明理由（1句话）
7. 总输出不超过5行

示例输出格式：
1. 用[火焰冲击]攻击敌方3/2随从
2. 打出[冰霜新星]冻结全场
3. 用[暴风城勇士]攻击敌方英雄
4. 英雄技能攻击敌方嘲讽随从，再用法术解掉2/1

请使用中文回答。";
    }
}
