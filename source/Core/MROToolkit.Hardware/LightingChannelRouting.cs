namespace MROToolkit.Hardware;

/// <summary>灯光意图应该走哪条通道。</summary>
internal enum LightingChannelPlan
{
	/// <summary>交给后端服务（GCU/MQTT 等）。</summary>
	RemoteService,

	/// <summary>没有后端服务时的本地通道（HID/EC 直控）。</summary>
	LocalChannel,

	/// <summary>既没有服务也没有本地通道。</summary>
	Unsupported
}

internal static class LightingChannelRouting
{

	internal static LightingChannelPlan Decide(bool hasService, bool topicKnown, bool localSupported)
	{
		if (hasService)
		{
			return LightingChannelPlan.RemoteService;
		}
		if (!topicKnown)
		{
			return LightingChannelPlan.Unsupported;
		}
		return localSupported ? LightingChannelPlan.LocalChannel : LightingChannelPlan.Unsupported;
	}
}
