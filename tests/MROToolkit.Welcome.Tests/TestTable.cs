using System;
using System.Collections.Generic;
using Xunit;

namespace MROToolkit.Tests;

// 表驱动断言：多组数据在单个测试内逐条校验，失败时汇总全部不匹配项。
internal static class TestTable
{
    public static void Run<T>(string name, IEnumerable<T> cases, Action<T> check)
    {
        var failures = new List<string>();
        int count = 0;
        foreach (T item in cases)
        {
            count++;
            try
            {
                check(item);
            }
            catch (Exception ex)
            {
                failures.Add($"{name}({item}): {ex.Message}");
            }
        }

        Assert.True(failures.Count == 0,
            $"{failures.Count}/{count} 条用例失败：\n" + string.Join("\n", failures));
    }
}
