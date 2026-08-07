namespace ColonizationTracker.Materials;

/// <summary>页面结构不符合预期（选择器未命中/数值格式未知）。携带页面上下文。</summary>
public sealed class InaraParseException : Exception
{
    public InaraParseException(string message) : base(message) { }
    public InaraParseException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>网络层失败（连续重试后仍 503/429/5xx，或 4xx 直接失败）。</summary>
public sealed class InaraFetchException : Exception
{
    public InaraFetchException(string message) : base(message) { }
    public InaraFetchException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>请求过于频繁（用户短时间内重复触发抓取），提示稍后再试。</summary>
public sealed class InaraRateLimitException : Exception
{
    public InaraRateLimitException(string message) : base(message) { }
}
