# 大模型公共能力

## 边界与接入

本功能是应用底座，本身不包含翻译业务、OCR 联动、聊天、MCP 或自主 Agent。现有 OCR 保持离线。工具依赖 `Tbox.Core.ModelServices.ITextModelService`，提交消息和可选模型引用，不接触密钥或提供商 HTTP 数据结构；用户后续新增的独立[翻译工具](translation.md)复用此接口。

在「翻译 → 模型服务」或「截图 → 文字识别 → 模型服务」可以维护多个连接，两个入口使用同一份配置。首版仅实现 **OpenAI 兼容 Chat Completions**，不将 Responses、Anthropic、Gemini 原生接口冒充为兼容协议；本机模型服务可使用其 OpenAI 兼容端点。API 地址应为基础地址（如 `https://api.example.com/v1`），页面显示实际 `/chat/completions` 请求地址。远程必须使用 HTTPS，本机回环地址可使用 HTTP。

模型服务采用“连接列表 → 添加/编辑子页”。列表显示连接、地址、当前配置的测试状态和模型数。添加/编辑页只收名称、基础地址、协议、密钥和模型目录，保存后停留在编辑页，可继续获取模型或测试。预设仅保留 OpenAI、DeepSeek、ZenMux，均按 OpenAI 兼容 Chat Completions 接入；Anthropic / Gemini 不提供，也不冒充兼容。新增连接默认选中 DeepSeek，地址与 `deepseek-chat` 预填（1.1.80 起改为 `deepseek-flash`）；自定义接口切换时清空未保存的名称、地址、密钥和模型。

1.1.63 共用控件渲染：[连接列表](images/model-services-list-1.1.63.png)、[预设服务商](images/model-services-preset-1.1.63.png)、[自定义接口](images/model-services-custom-1.1.63.png)。截图来自 800 宽布局测试，使用临时连接与模拟凭据，不包含真实密钥。旧图 `model-services-simple.jpg` 记录 1.1.57 的单表单形态，不再代表 1.1.63。

1.1.73 [添加连接页](images/model-services-add-1.1.73.png)在页头下方留 16 个逻辑单位，分段条在表单左侧按两个选项的内容定宽。预览来自 800 宽的共用控件布局测试。

1.1.63 的 Windows 覆盖安装、凭据连续访问和安装版验证在打包后记录；1.1.57 的 Mac 安装记录保留在发布历史。

2026-11-16 起 DeepSeek 预设默认模型改为 `deepseek-flash`；另一个可用 ID 为 `deepseek-v4-pro`。两者默认开启思考模式，Tbox 对 `api.deepseek.com` 的请求附带 `thinking: {"type": "disabled"}`，其他地址的请求不变。依据为 [DeepSeek 价格页](https://api-docs.deepseek.com/quick_start/pricing) 与 [思考模式说明](https://api-docs.deepseek.com/guides/thinking_mode)，2026-11-16 查阅。

每个连接支持多个模型 ID，通过“手动添加”或“获取模型”维护。获取后可按模型 ID 搜索并勾选，已有模型预先勾选，手动添加的模型也可在此保留。点击“更新列表”后回到连接页保存。获取只采用响应里的 `id`。ZenMux 的 ID 为供应商/模型 slug，必须完整保留。获取到模型并不等于它有调用权限或支持推理。

1.1.90 起，连接列表下方集中显示各连接的模型。拖动左侧把手可上下排序，松手后自动保存。翻译等未指定模型的调用使用列表首位。升级时，原来保存的默认模型排在首位。新增模型排在末尾。[模型排序截图](images/model-services-order-1.1.90.png)。

[模型选择窗口预览](images/model-picker-1.1.83.png)使用模拟目录。

[重新打开后显示“可用”的连接列表示例](images/model-verified-after-restart-1.1.97.png)，使用模拟接口验证。

## 密钥

2026-11-16 起（1.1.76），API 密钥以明文保存在用户应用配置目录的 `model-services.json`，与连接信息放在一起，不再使用系统钥匙串或 Windows 凭据管理器。任何能读取该文件的程序或人都能看到密钥，不要共享或同步该文件；建议使用独立、限额、可撤销的 API Key。密钥不进入日志、提示词、错误信息或版本库，也不要放进 URL。

每个连接都必须填写密钥。编辑页用遮挡输入框显示已保存的密钥，“显示 / 隐藏”切换明文；修改后点击保存即可，删除连接时一并删除密钥。离开页面后输入框恢复遮挡。公共文本接口 `ModelConfiguration` 不包含密钥，工具无法读取。

旧版本保存在系统凭据库的密钥，首次加载配置时读取并写入 `model-services.json`，写入成功后再删除旧凭据；读取失败时保留旧引用，下次启动重试。不自动跟随重定向，不跨域传递密钥，不放宽 TLS 证书校验。

## 调用与状态

保存不发请求；“测试调用”只在点击后发送固定的 `Reply with OK.`，最多请求 32 输出 token，可能产生服务商费用。软件启动、窗口打开及列表获取都不会自动生成内容。没有用户提供的 API 配置或付费许可时，开发测试使用模拟 HTTP 响应，不进行真实付费调用。

1.1.97 起，已保存的连接测试成功后显示“可用”，重启或升级继续保留。草稿测试成功后点击保存也会记住结果。更改名称、协议、地址、密钥或连接内模型列表需要重新测试；调整连接列表下方的全局模型顺序保留验证结果。旧版连接需要手动测试一次。只在本次文本流正常结束时标记通过；达到输出上限、内容受限、取消、中断和异常不能当作成功。通过只证明所选模型本次文本请求可用，不推断视觉/音频能力或以后一定可用。

统一接口支持流式文本片段、结束原因、服务返回的 token 用量（不返回则未知）、超时、取消和分类错误。默认全程超时 120 秒，文本生成最多同时 3 个。无自动重试、无自动跨服务回退；遇到工具调用不执行并报错。消息与配置按请求快照，输入最多 100 条/10 万字符，输出最多 10 万字符，响应有字节/行长度限制。工具应自行保留已收到片段并标记取消或失败后的部分结果，不能把任意结束原因都当成功。

```csharp
ITextModelService models = controller.Models;
var request = new TextGenerationRequest([new("user", input)])
{
    // Model = new(connectionId, modelId), // 省略时使用模型列表首位
    MaxOutputTokens = 1024
};
await foreach (var item in models.GenerateAsync(request, cancellationToken))
{
    // item.Text：增量；item.FinishReason：结束原因，stop 才是正常完成。
    // item.Usage：可选的实际用量。调用方负责业务展示，不管理密钥。
}
```

## 参考与验证

2026-11-11 查阅 PixPin 官方快速上手（本地 OCR 与结果操作）、Listary 官方网站（原工作流中的轻量工具）；未在本次资料中找到二者的同类模型服务配置流程。补充参考 [Cherry Studio 自定义服务商官方文档](https://github.com/CherryHQ/cherry-studio-docs/blob/main/pre-basic/providers/zi-ding-yi-fu-wu-shang.md) 的统一连接、模型获取及手动添加。证据为官方文字说明，版本未知，不是竞品客户端实测。Tbox 保留自己的紫晶样式、侧栏与单一主窗口，不照搬聊天/助手体系。此前翻译示例原型不属于实施范围。

验证应覆盖核心规则、模拟网络、明文配置读写、旧凭据迁移（假凭据存储）与真实共用控件。Mac 必须使用原持久签名和原安装路径；Windows 凭据存储、签名安装和升级需要 Windows 实机独立验收，不以 Mac 单测或交叉编译代替。

### 1.1.55 本轮记录

- 126 项核心、217 项桌面、45 项发布事务检查通过；19 项 Mac 原生文件面板回归、桥接编译及签名策略检查通过。桌面测试包含 680/800/1280 宽度共用布局、密钥失败保护、错误脱敏，以及服务未结束前就交付首片段的流式验证。
- Windows 目标交叉编译通过（0 警告、0 错误），Windows 用户设备、系统凭据库及覆盖安装未实测。
- Mac 1.1.55 复用原持久签名，在原 `/Applications/Tbox.app` 从 1.1.52 覆盖安装。打包包含离线 OCR、像素裁剪、实际媒体解码与三格式导出检查。
- 包内和安装版 `--smoke-test <TEMP 目录> --verify-model-services` 均通过：仅使用随机临时凭据，真实钥匙串保存、读取、替换、删除和不回填密钥检查通过；HTTP 被进程内模拟替代，真实 API 调用为 0，测试凭据已清理，不触碰用户连接。
- 安装版直接命令行检查不具有屏幕授权，未冒充取帧通过；随后通过系统正常启动进程（34875）的权限探针确认 `screenPermission=true`、`captureVerified=true`，实际取得 3024×1964 帧，没有重新申请授权。
- 真实提供商兼容性、计费/额度、后续两个含此功能版本之间的凭据持续访问仍待配置与升级验收。
- 安装版共用控件渲染：[密钥已保存状态](images/model-services-saved.jpg)。这不是竞品截图，也不是交互录像；具体操作结果以上述自动化探针为准。
