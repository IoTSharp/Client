using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using IoTSharp.Client.Models;

namespace IoTSharp.Client.Services;

public sealed class IoTSharpApiClient : IDisposable
{
    private const int ApiSuccess = 10000;
    private const int ApiInvalidData = 10016;
    private const int ApiUserTokenNotAvailable = 10030;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    private readonly object _sessionLock = new();
    private Session? _session;
    private long _sessionGeneration;
    private Task<Session>? _refreshTask;

    public Guid CustomerId
    {
        get
        {
            lock (_sessionLock)
            {
                return _session?.CustomerId ?? Guid.Empty;
            }
        }
    }

    /// <summary>清除当前实例会话，并使正在进行的续期无法写回旧令牌。</summary>
    public void Logout()
    {
        lock (_sessionLock)
        {
            ClearSession();
        }
    }

    /// <summary>在指定 IoTSharp 实例生成一次登录验证码。</summary>
    public async Task<CaptchaSession> CreateCaptchaAsync(string serverUrl, CancellationToken cancellationToken = default)
    {
        var baseAddress = ParseBaseAddress(serverUrl);
        var clientId = Guid.NewGuid().ToString("N");
        var result = await SendAsync<ApiEnvelope<CaptchaResponse>>(
            baseAddress, HttpMethod.Get, $"api/Captcha/Index?clientid={Uri.EscapeDataString(clientId)}", cancellationToken);
        var data = EnsureData(result, "获取验证码失败。");
        return new CaptchaSession(clientId, data.BigImage ?? string.Empty, data.SmallImage ?? string.Empty, data.Yheight);
    }

    /// <summary>登录指定实例，读取用户归属后在内存建立会话。</summary>
    public async Task<UserContext> LoginAsync(
        string serverUrl,
        string userName,
        string password,
        string captchaClientId,
        double captchaMove,
        CancellationToken cancellationToken = default)
    {
        var baseAddress = ParseBaseAddress(serverUrl);
        long generation;
        lock (_sessionLock)
        {
            ClearSession();
            generation = _sessionGeneration;
        }

        var loginEnvelope = await SendAsync<ApiEnvelope<LoginResponse>>(
            baseAddress,
            HttpMethod.Post,
            "api/Account/Login",
            cancellationToken,
            body: new
            {
                userName,
                password,
                captchaClientId,
                captchaMove = (int)Math.Round(captchaMove)
            });

        var token = ReadToken(loginEnvelope, "登录失败。");
        var refreshAt = GetRefreshTime(token);
        var profile = await SendAsync<ApiEnvelope<MyInfoResponse>>(
            baseAddress, HttpMethod.Get, "api/Account/MyInfo", cancellationToken, token.AccessToken);
        var user = ParseUserContext(profile);

        lock (_sessionLock)
        {
            if (_sessionGeneration != generation)
            {
                throw new SessionExpiredException();
            }

            _session = new Session(baseAddress, token, refreshAt, user.CustomerId, generation);
        }

        return user;
    }

    /// <summary>读取当前会话的用户、客户和租户信息。</summary>
    public async Task<UserContext> GetCurrentUserAsync(CancellationToken cancellationToken = default)
    {
        var result = await ReadAuthorizedAsync<MyInfoResponse>(
            HttpMethod.Get, "api/Account/MyInfo", cancellationToken);
        return ParseUserContext(result);
    }

    private static UserContext ParseUserContext(ApiEnvelope<MyInfoResponse> result)
    {
        if (result.Code == ApiUserTokenNotAvailable)
        {
            throw new SessionExpiredException();
        }

        var data = EnsureData(result, "获取当前用户失败。");
        var customerId = data.Customer?.Id ?? Guid.Empty;
        if (customerId == Guid.Empty)
        {
            throw new InvalidOperationException("当前账号未分配客户，无法查询设备。");
        }

        return new UserContext(
            customerId,
            data.Customer?.Name ?? "未命名客户",
            data.Tenant?.Name ?? "未命名租户",
            data.Name ?? data.Email ?? "未知用户",
            data.Email ?? string.Empty,
            data.Roles ?? string.Empty);
    }

    public async Task<IReadOnlyList<DeviceSummary>> GetDevicesAsync(
        Guid customerId,
        string? name,
        bool onlyActive,
        CancellationToken cancellationToken = default)
    {
        var query = new List<string>
        {
            $"customerId={customerId:D}",
            "offset=0",
            "limit=100",
            $"onlyActive={onlyActive.ToString().ToLowerInvariant()}"
        };

        if (!string.IsNullOrWhiteSpace(name))
        {
            query.Add($"name={Uri.EscapeDataString(name)}");
        }

        var result = await ReadAuthorizedAsync<PagedResponse<DeviceSummaryDto>>(
            HttpMethod.Get, $"api/Devices/Customers?{string.Join("&", query)}", cancellationToken);
        var data = EnsureData(result, "获取设备列表失败。");
        return data.Rows?
            .Select(device => new DeviceSummary(
                device.Id,
                device.Name ?? "未命名设备",
                ToDisplayString(device.DeviceType),
                ToDisplayString(device.IdentityType),
                device.IdentityValue ?? string.Empty,
                device.Active,
                device.LastActivityDateTime))
            .ToArray() ?? Array.Empty<DeviceSummary>();
    }

    public async Task<DeviceDetail> GetDeviceDetailAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var result = await ReadAuthorizedAsync<DeviceDetailDto>(
            HttpMethod.Get, $"api/Devices/{deviceId:D}", cancellationToken);
        var data = EnsureData(result, "获取设备详情失败。");
        return new DeviceDetail(
            data.Id,
            data.Name ?? "未命名设备",
            ToDisplayString(data.DeviceType),
            ToDisplayString(data.IdentityType),
            data.IdentityValue ?? string.Empty,
            data.Owner ?? string.Empty,
            data.CustomerName ?? string.Empty,
            data.TenantName ?? string.Empty,
            data.Timeout,
            data.Active,
            data.LastActivityDateTime);
    }

    public async Task<IReadOnlyList<DataValueItem>> GetAttributeLatestAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var result = await ReadAuthorizedAsync<List<DataPointDto>>(
            HttpMethod.Get, $"api/Devices/{deviceId:D}/AttributeLatest", cancellationToken);
        var data = EnsureData(result, "获取设备属性失败。");
        return data.Select(MapDataPoint).ToArray();
    }

    public async Task<IReadOnlyList<DataValueItem>> GetTelemetryLatestAsync(Guid deviceId, CancellationToken cancellationToken = default)
    {
        var result = await ReadAuthorizedAsync<List<DataPointDto>>(
            HttpMethod.Get, $"api/Devices/{deviceId:D}/TelemetryLatest", cancellationToken);
        var data = EnsureData(result, "获取最新遥测失败。");
        return data.Select(MapDataPoint).ToArray();
    }

    public async Task<IReadOnlyList<DataValueItem>> QueryTelemetryAsync(
        Guid deviceId,
        TelemetryQuery query,
        CancellationToken cancellationToken = default)
    {
        var result = await ReadAuthorizedAsync<List<DataPointDto>>(
            HttpMethod.Post,
            $"api/Devices/{deviceId:D}/TelemetryData",
            cancellationToken,
            new
            {
                keys = query.Keys,
                begin = query.BeginUtc,
                end = query.EndUtc,
                every = query.Every,
                aggregate = query.Aggregate
            });

        var data = EnsureData(result, "查询遥测数据失败。");
        return data.Select(MapDataPoint).ToArray();
    }

    /// <summary>解析实例地址并保留部署路径。未填写协议时使用 HTTPS。</summary>
    private static Uri ParseBaseAddress(string serverUrl)
    {
        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            throw new InvalidOperationException("请输入 IoTSharp 服务地址。");
        }

        var normalized = serverUrl.Trim();
        if (!normalized.Contains("://", StringComparison.Ordinal))
        {
            normalized = $"https://{normalized}";
        }

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https") || string.IsNullOrEmpty(address.Host) ||
            address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
        {
            throw new InvalidOperationException("请输入有效的 IoTSharp HTTP 或 HTTPS 实例地址。");
        }

        return new Uri(address.AbsoluteUri.TrimEnd('/') + "/", UriKind.Absolute);
    }

    /// <summary>使用当前会话执行只读操作，遇到 401 时至多续期后重发一次。</summary>
    private async Task<ApiEnvelope<T>> ReadAuthorizedAsync<T>(
        HttpMethod method, string path, CancellationToken cancellationToken, object? body = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Session session;
        lock (_sessionLock)
        {
            session = _session ?? throw new SessionExpiredException();
        }

        var refreshed = DateTimeOffset.UtcNow >= session.RefreshAt;
        if (refreshed)
        {
            session = await RefreshAsync(session, cancellationToken);
        }

        ApiEnvelope<T> result;
        try
        {
            result = await SendAsync<ApiEnvelope<T>>(session.BaseAddress, method, path, cancellationToken, session.Token.AccessToken, body);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized && !refreshed)
        {
            session = await RefreshAsync(session, cancellationToken);
            try
            {
                result = await SendAsync<ApiEnvelope<T>>(session.BaseAddress, method, path, cancellationToken, session.Token.AccessToken, body);
            }
            catch (HttpRequestException retryError) when (retryError.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw ExpireSession(session);
            }
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw ExpireSession(session);
        }

        lock (_sessionLock)
        {
            EnsureCurrentSession(session);
        }

        if (result.Code == ApiUserTokenNotAvailable)
        {
            throw ExpireSession(session);
        }

        return result;
    }

    /// <summary>同一会话的并行请求共享续期结果。单个调用取消时仅停止等待。</summary>
    private Task<Session> RefreshAsync(Session session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sessionLock)
        {
            var current = EnsureCurrentSession(session);
            if (!ReferenceEquals(current, session))
            {
                return Task.FromResult(current);
            }

            if (_refreshTask is not { IsCompleted: false })
            {
                _refreshTask = RefreshCurrentSessionAsync(session);
            }

            return _refreshTask.WaitAsync(cancellationToken);
        }
    }

    private async Task<Session> RefreshCurrentSessionAsync(Session session)
    {
        if (string.IsNullOrWhiteSpace(session.Token.RefreshToken))
        {
            throw ExpireSession(session);
        }

        ApiEnvelope<LoginResponse> result;
        try
        {
            result = await SendAsync<ApiEnvelope<LoginResponse>>(
                session.BaseAddress,
                HttpMethod.Post,
                "api/Account/RefreshToken",
                CancellationToken.None,
                session.Token.AccessToken,
                new { token = session.Token.AccessToken, refreshToken = session.Token.RefreshToken });
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw ExpireSession(session);
        }

        if (result.Code is ApiInvalidData or ApiUserTokenNotAvailable)
        {
            throw ExpireSession(session);
        }

        var token = ReadToken(result, "会话续期失败，请稍后重试。", includeServerMessage: false);
        if (string.IsNullOrWhiteSpace(token.RefreshToken))
        {
            throw new InvalidOperationException("服务端未返回续期令牌，请稍后重试。");
        }

        var refreshed = session with { Token = token, RefreshAt = GetRefreshTime(token) };
        lock (_sessionLock)
        {
            EnsureCurrentSession(session);
            _session = refreshed;
        }

        return refreshed;
    }

    /// <summary>在会话锁内检查登录代次，防止旧请求使用另一实例的令牌。</summary>
    private Session EnsureCurrentSession(Session session)
    {
        if (_session is not { } current || current.Generation != session.Generation)
        {
            throw new OperationCanceledException("当前会话已结束或切换。");
        }

        return current;
    }

    private InvalidOperationException ExpireSession(Session session)
    {
        lock (_sessionLock)
        {
            if (!ReferenceEquals(EnsureCurrentSession(session), session))
            {
                return new InvalidOperationException("会话已更新，请重试当前操作。");
            }

            ClearSession();
        }

        return new SessionExpiredException();
    }

    private void ClearSession()
    {
        _session = null;
        _refreshTask = null;
        _sessionGeneration++;
    }

    /// <summary>优先使用令牌相对有效期，兼容只返回绝对过期时间的实例。</summary>
    private static DateTimeOffset GetRefreshTime(TokenResponse token)
    {
        if (string.IsNullOrWhiteSpace(token.RefreshToken))
        {
            return DateTimeOffset.MaxValue;
        }

        var now = DateTimeOffset.UtcNow;
        var expiry = token.ExpiresAt ?? DateTimeOffset.MaxValue;
        if (token.ExpiresInSeconds > 0 && token.ExpiresInSeconds < (DateTimeOffset.MaxValue - now).TotalSeconds)
        {
            expiry = now.AddSeconds(token.ExpiresInSeconds);
        }

        if (expiry == DateTimeOffset.MaxValue)
        {
            return expiry;
        }

        var leadSeconds = Math.Clamp((expiry - now).TotalSeconds / 10, 0, 120);
        return expiry.AddSeconds(-leadSeconds);
    }

    private async Task<T> SendAsync<T>(
        Uri baseAddress, HttpMethod method, string path, CancellationToken cancellationToken,
        string? accessToken = null, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(baseAddress, path));
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json");
        }

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var message = response.StatusCode == HttpStatusCode.Forbidden
                ? "当前账号没有执行此操作的权限（403）。"
                : $"IoTSharp 请求失败（HTTP {(int)response.StatusCode}）。";
            throw new HttpRequestException(message, null, response.StatusCode);
        }

        var content = await response.Content.ReadAsStringAsync(cancellationToken);
        var data = JsonSerializer.Deserialize<T>(content, JsonOptions);
        return data ?? throw new InvalidOperationException("服务端返回了无法解析的数据。");
    }

    private static TokenResponse ReadToken(ApiEnvelope<LoginResponse> envelope, string defaultMessage, bool includeServerMessage = true)
    {
        var token = EnsureData(envelope, defaultMessage, includeServerMessage).Token;
        return token is null || string.IsNullOrWhiteSpace(token.AccessToken)
            ? throw new InvalidOperationException("服务端未返回访问令牌。")
            : token;
    }

    private static T EnsureData<T>(ApiEnvelope<T> envelope, string defaultMessage, bool includeServerMessage = true)
    {
        if (envelope.Code is 0 or 200 or ApiSuccess && envelope.Data is { } data)
        {
            return data;
        }

        throw new InvalidOperationException(includeServerMessage ? envelope.Message ?? defaultMessage : defaultMessage);
    }

    private static DataValueItem MapDataPoint(DataPointDto item)
        => new(
            item.KeyName ?? "未命名键",
            ToDisplayString(item.DataType),
            ToDisplayString(item.Value),
            item.DateTime);

    private static string ToDisplayString(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number => element.ToString(),
            JsonValueKind.True => bool.TrueString,
            JsonValueKind.False => bool.FalseString,
            JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
            _ => element.GetRawText()
        };
    }

    public void Dispose()
    {
        Logout();
        _httpClient.Dispose();
    }

    private sealed record Session(Uri BaseAddress, TokenResponse Token, DateTimeOffset RefreshAt, Guid CustomerId, long Generation);

    private sealed class ApiEnvelope<T>
    {
        [JsonPropertyName("code")]
        public int Code { get; set; }

        [JsonPropertyName("message")]
        public string? Message { get; set; }

        [JsonPropertyName("msg")]
        public string? LegacyMessage
        {
            set
            {
                if (string.IsNullOrWhiteSpace(Message))
                {
                    Message = value;
                }
            }
        }

        [JsonPropertyName("data")]
        public T? Data { get; set; }
    }

    private sealed class CaptchaResponse
    {
        [JsonPropertyName("bigImage")]
        public string? BigImage { get; set; }

        [JsonPropertyName("smallImage")]
        public string? SmallImage { get; set; }

        [JsonPropertyName("yheight")]
        public double Yheight { get; set; }
    }

    private sealed class LoginResponse
    {
        [JsonPropertyName("token")]
        public TokenResponse? Token { get; set; }
    }

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; set; }

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; set; }

        [JsonPropertyName("expires_in")]
        public long ExpiresInSeconds { get; set; }

        [JsonPropertyName("expires")]
        public DateTimeOffset? ExpiresAt { get; set; }
    }

    private sealed class MyInfoResponse
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("email")]
        public string? Email { get; set; }

        [JsonPropertyName("roles")]
        public string? Roles { get; set; }

        [JsonPropertyName("customer")]
        public NamedEntityDto? Customer { get; set; }

        [JsonPropertyName("tenant")]
        public NamedEntityDto? Tenant { get; set; }
    }

    private sealed class NamedEntityDto
    {
        [JsonPropertyName("id")]
        public Guid Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private sealed class PagedResponse<T>
    {
        [JsonPropertyName("rows")]
        public List<T>? Rows { get; set; }
    }

    private sealed class DeviceSummaryDto
    {
        [JsonPropertyName("id")]
        public Guid Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("identityValue")]
        public string? IdentityValue { get; set; }

        [JsonPropertyName("deviceType")]
        public JsonElement DeviceType { get; set; }

        [JsonPropertyName("identityType")]
        public JsonElement IdentityType { get; set; }

        [JsonPropertyName("active")]
        public bool Active { get; set; }

        [JsonPropertyName("lastActivityDateTime")]
        public DateTime? LastActivityDateTime { get; set; }
    }

    private sealed class DeviceDetailDto
    {
        [JsonPropertyName("id")]
        public Guid Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("deviceType")]
        public JsonElement DeviceType { get; set; }

        [JsonPropertyName("identityType")]
        public JsonElement IdentityType { get; set; }

        [JsonPropertyName("identityValue")]
        public string? IdentityValue { get; set; }

        [JsonPropertyName("owner")]
        public string? Owner { get; set; }

        [JsonPropertyName("customerName")]
        public string? CustomerName { get; set; }

        [JsonPropertyName("tenantName")]
        public string? TenantName { get; set; }

        [JsonPropertyName("timeout")]
        public int Timeout { get; set; }

        [JsonPropertyName("active")]
        public bool Active { get; set; }

        [JsonPropertyName("lastActivityDateTime")]
        public DateTime? LastActivityDateTime { get; set; }
    }

    private sealed class DataPointDto
    {
        [JsonPropertyName("keyName")]
        public string? KeyName { get; set; }

        [JsonPropertyName("dataType")]
        public JsonElement DataType { get; set; }

        [JsonPropertyName("dateTime")]
        public DateTime? DateTime { get; set; }

        [JsonPropertyName("value")]
        public JsonElement Value { get; set; }
    }
}
