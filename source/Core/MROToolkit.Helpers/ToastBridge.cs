using System;

namespace MROToolkit.Helpers;

public static class ToastBridge
{
    public static Action<string>? FailureCallback;
    public static Action<string>? NoticeCallback;

    public static void ShowFailure(string message)
    {
        try { FailureCallback?.Invoke(message); } catch { }
    }

    public static void ShowNotice(string message)
    {
        try { NoticeCallback?.Invoke(message); } catch { }
    }
}
