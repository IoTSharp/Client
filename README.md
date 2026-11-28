# IoTSharp Client

IoTSharp 原生运维客户端，使用 .NET 11 MAUI 开发，目标为 Windows、macOS（Mac Catalyst）、iPhone 和 Android。微信小程序的接入和交付进度见 [路线图](ROADMAP.md)。

## 当前源码功能

- 登录 IoTSharp 服务
- 处理 IoTSharp 登录滑块验证码
- 临近过期时在业务查询前尝试续期，会话失效后提示重新登录
- 获取当前用户 / 客户 / 租户上下文
- 按客户加载设备列表并支持名称筛选
- 查看设备详情和最新属性
- 查看设备最新遥测数据
- 按时间范围、keys、every、aggregate 查询聚合遥测数据
- 快速切换最近 1 小时 / 24 小时 / 7 天查询窗口
- 以图形方式预览最新数值型遥测快照和聚合趋势

## 本地运行

在客户端仓库根目录运行。SDK 版本见 `global.json`，MAUI 程序包版本见 `Directory.Packages.props`。开发机需要对应目标的 .NET MAUI 工作负载。iPhone 与 Mac Catalyst 需要配套的 Mac 和 Xcode。

```bash
dotnet build IoTSharp.Client/IoTSharp.Client.csproj -t:Run -f net11.0-windows10.0.19041.0 -p:TargetFrameworks=net11.0-windows10.0.19041.0
dotnet build IoTSharp.Client/IoTSharp.Client.csproj -t:Run -f net11.0-android -p:TargetFrameworks=net11.0-android
```

Windows 与 Android 可按目标选一条命令。Apple 平台目标为 `net11.0-ios` 和 `net11.0-maccatalyst`，可在配有工作负载的环境中打开 `IoTSharp.Client.slnx` 运行。

## 使用说明

1. 输入可从当前设备访问的 IoTSharp 服务地址，例如 `https://iotsharp.online`
2. 输入用户名和密码
3. 点击刷新验证码，移动滑块使拼图块与缺口对齐，再登录
4. 登录成功后，在设备列表选择设备
5. 打开设备详情查看属性、最新遥测和聚合查询结果
6. 使用快捷时间按钮快速切换查询范围，并查看图形化趋势预览

会话令牌保存在内存中。平台续期接口要求访问令牌仍有效，若平台已拒绝旧令牌，客户端清理会话并回到登录页。

## 技术说明

- 原生界面使用 .NET MAUI，视图模型使用 CommunityToolkit.Mvvm。
- 数据通过 `HttpClient` 访问 IoTSharp REST API。
