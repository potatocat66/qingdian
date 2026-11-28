using System.Collections.Concurrent;

namespace WinuiClicker;

/// <summary>
/// 轻量功能隔离器：每个功能单独计数，异常只影响自己。
/// 同一功能连续失败达到阈值后自动熔断（禁用），其它功能继续工作。
/// </summary>
public static class FaultGuard
{
    public sealed class FeatureState
    {
        public int ConsecutiveFailures;
        public long TotalFailures;
        public string? LastError;
        public bool Disabled;
        public bool AutoDisabled;
    }

    private const int DefaultMaxFailures = 5;

    private static readonly ConcurrentDictionary<string, FeatureState> States = new();

    /// <summary>某个功能被熔断时触发（用于界面提示）。</summary>
    public static event Action<string, string>? AutoDisabled;

    public static bool IsDisabled(string feature)
        => States.TryGetValue(feature, out var state) && state.Disabled;

    public static FeatureState? GetState(string feature)
        => States.TryGetValue(feature, out var state) ? state : null;

    /// <summary>执行一个可能抛异常的动作；失败只记录并计数，不向上抛。</summary>
    public static bool Run(string feature, Action action, int maxFailures = DefaultMaxFailures)
    {
        if (IsDisabled(feature))
        {
            Log.Write($"[隔离] {feature} 已熔断，跳过执行");
            return false;
        }

        try
        {
            action();
            if (States.TryGetValue(feature, out var ok)) ok.ConsecutiveFailures = 0;
            return true;
        }
        catch (Exception ex)
        {
            Register(feature, ex, maxFailures);
            return false;
        }
    }

    /// <summary>带返回值的版本；失败返回 default。</summary>
    public static T? Run<T>(string feature, Func<T> action, int maxFailures = DefaultMaxFailures)
    {
        if (IsDisabled(feature))
        {
            Log.Write($"[隔离] {feature} 已熔断，跳过执行");
            return default;
        }

        try
        {
            var result = action();
            if (States.TryGetValue(feature, out var ok)) ok.ConsecutiveFailures = 0;
            return result;
        }
        catch (Exception ex)
        {
            Register(feature, ex, maxFailures);
            return default;
        }
    }

    /// <summary>async 入口的兜底（async void 里未捕获的异常会直接崩进程）。</summary>
    public static async void RunAsync(string feature, Func<Task> action, int maxFailures = DefaultMaxFailures)
    {
        if (IsDisabled(feature)) return;

        try
        {
            await action().ConfigureAwait(true);
            if (States.TryGetValue(feature, out var ok)) ok.ConsecutiveFailures = 0;
        }
        catch (Exception ex)
        {
            Register(feature, ex, maxFailures);
        }
    }

    public static void Register(string feature, Exception exception, int maxFailures = DefaultMaxFailures)
    {
        var state = States.GetOrAdd(feature, _ => new FeatureState());
        state.TotalFailures++;
        state.ConsecutiveFailures++;
        state.LastError = exception.Message;
        Log.Write($"[隔离] {feature} 第 {state.ConsecutiveFailures} 次失败: {exception}");

        if (!state.AutoDisabled && maxFailures > 0 && state.ConsecutiveFailures >= maxFailures)
        {
            state.AutoDisabled = true;
            state.Disabled = true;
            Log.Write($"[隔离] {feature} 连续失败 {maxFailures} 次，已自动停用该功能");
            try { AutoDisabled?.Invoke(feature, exception.Message); } catch { }
        }
    }

    /// <summary>手动恢复某个功能（例如用户重新打开对应开关）。</summary>
    public static void Reset(string feature)
    {
        if (!States.TryGetValue(feature, out var state)) return;
        state.ConsecutiveFailures = 0;
        state.Disabled = false;
        state.AutoDisabled = false;
        Log.Write($"[隔离] {feature} 已恢复");
    }

    public static void ResetAll()
    {
        foreach (var state in States.Values)
        {
            state.ConsecutiveFailures = 0;
            state.Disabled = false;
            state.AutoDisabled = false;
        }
    }
}
