# HDT AI 助手插件

基于 Hearthstone-Deck-Tracker 的 AI 出牌建议助手，通过实时读取 HDT 已处理的游戏状态，调用 AI 大模型提供对局分析和出牌建议。

## 项目结构

```
HDT.AIBridge/     # HDT 插件，从 Core.Game 读取游戏状态，通过 HTTP API 提供数据
HDT.AIOverlay/    # 独立的 WPF 覆盖层应用，接收游戏状态并展示 AI 建议
libs/             # HDT 依赖的 DLL（仅用于编译）
```

## 编译

需要 .NET Framework 4.7.2 Developer Pack 和 MSBuild。

```powershell
msbuild HDT.AIBridge\HDT.AIBridge.csproj /p:Configuration=Release /p:Platform=x86
msbuild HDT.AIOverlay\HDT.AIOverlay.csproj /p:Configuration=Release /p:Platform=x86
```

## 部署

### 1. 部署 AIBridge 插件

复制编译后的 `AIBridge.dll` 到 HDT 用户插件目录：

```powershell
Copy-Item "HDT.AIBridge\bin\x86\Release\AIBridge.dll" "$env:APPDATA\HearthstoneDeckTracker\Plugins\AIBridge.dll"
```

### 2. 配置 AI

创建配置文件 `%AppData%\HearthstoneDeckTracker\AIOverlay\config.json`（参考 `config.example.json`）：

```json
{
  "BridgeUrl": "http://localhost:16879",
  "AI": {
    "ApiKey": "你的 API Key（也可通过环境变量 AI_API_KEY 设置）",
    "BaseUrl": "https://api.openai.com/v1",
    "Model": "gpt-4o-mini",
    "Temperature": 0.3,
    "MaxTokens": 500
  },
  "Overlay": {
    "X": 800,
    "Y": 300,
    "Opacity": 0.9,
    "FontSize": 13
  }
}
```

### 3. 启动

1. 启动 Hearthstone-Deck-Tracker（自动加载 AIBridge 插件，HTTP Server 监听 localhost:16879）
2. 运行 `HDT.AIOverlay.exe`（可通过插件按钮或双击启动）
3. 进入游戏后，回合开始时浮层会自动显示 AI 建议

## 触发时机

- **回合开始**：我方回合抽完牌后自动触发 AI 分析
- **发现/抉择**：触发发现、抉择等选择行为时自动触发 AI 分析

## 配置说明

### config.json（Overlay 配置）

| 字段 | 说明 | 默认值 |
|------|------|--------|
| BridgeUrl | AIBridge 插件 HTTP 地址 | `http://localhost:16879` |
| AI.ApiKey | AI API Key（优先读取环境变量 `AI_API_KEY`） | `""` |
| AI.BaseUrl | AI 接口地址 | `https://api.openai.com/v1` |
| AI.Model | AI 模型名称 | `gpt-4o-mini` |
| AI.Temperature | 温度参数 | `0.3` |
| AI.MaxTokens | 最大输出 token | `500` |
| Overlay.X | 浮层 X 坐标（自动保存） | `800` |
| Overlay.Y | 浮层 Y 坐标（自动保存） | `300` |
| Overlay.Opacity | 浮层透明度 | `0.9` |
| Overlay.FontSize | 字体大小 | `13` |

### bridge-config.json（Bridge 配置，可选）

位置：`%AppData%\HearthstoneDeckTracker\AIOverlay\bridge-config.json`

| 字段 | 说明 | 默认值 |
|------|------|--------|
| Port | HTTP 服务器端口 | `16879` |

> 修改端口后需要同步修改 Overlay 的 `BridgeUrl`。

### 环境变量

| 变量 | 说明 |
|------|------|
| AI_API_KEY | AI API Key（优先级高于 config.json） |

## API 接口

AIBridge 插件提供以下 HTTP API：

| 端点 | 方法 | 说明 |
|------|------|------|
| `/api/status` | GET | 插件运行状态 |
| `/api/game-state` | GET | 当前游戏状态 |
| `/api/events` | GET | 游戏事件长轮询 |

## 日志

| 日志文件 | 内容 |
|---------|------|
| `%AppData%\HearthstoneDeckTracker\AIOverlay\bridge.log` | 插件日志（游戏状态变化） |
| `%AppData%\HearthstoneDeckTracker\AIOverlay\overlay.log` | Overlay 日志（连接和 AI 调用） |

## 注意事项

- AIBridge 完全依赖 HDT 已处理的 `Core.Game` 数据，**不读取游戏的 Power.log**
- 所有字段解析严格参照 HDT 现有的 Entity、Player、GameV2 等类
- 浮层顶部有拖动条可调整位置，右上角有关闭按钮
- 编译时需要引用 HDT 安装目录下的 `HearthstoneDeckTracker.exe` 和 `libs/HearthDb.dll`
