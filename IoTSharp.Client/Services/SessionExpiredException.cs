namespace IoTSharp.Client.Services;

/// <summary>当前会话不可续期，需要重新登录。</summary>
public sealed class SessionExpiredException : InvalidOperationException
{
    public SessionExpiredException() : base("登录会话已过期，请重新登录。")
    {
    }
}
