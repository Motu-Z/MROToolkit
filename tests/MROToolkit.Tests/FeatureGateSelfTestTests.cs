using System;
using MROToolkit.Hardware.Architecture;
using Xunit;

namespace MROToolkit.Tests;

public class FeatureGateSelfTestTests
{
    [Fact]
    public void SelfTestIgnoresAndRestoresRuntimeLocalEvidenceProvider()
    {
        Func<FeatureId, bool?> runtime = _ => true;
        var saved = FeatureGate.LocalChannelEvidenceProvider;
        FeatureGate.LocalChannelEvidenceProvider = runtime;
        try
        {
            string report = FeatureGate.RunSelfTest();
            Assert.Contains("[功能门控自测] PASS=", report);
            Assert.Contains("PASS mifs-keyboard-no-evidence", report);
            Assert.Contains("PASS gcu-keyboard-no-evidence", report);
            Assert.Contains("PASS undeclared-feature", report);
            Assert.Same(runtime, FeatureGate.LocalChannelEvidenceProvider);
        }
        finally
        {
            FeatureGate.LocalChannelEvidenceProvider = saved;
        }
    }
}
