namespace MROToolkit.Hardware;

internal enum BackendRoute
{

	None = 0,

	Gcu,

	LegacyMifs,

	Baolongda,

	AcpiEc,
	Ip3Wmi,
}

internal enum BackendFeature
{

	PerfModeSwitch,

	CustomProfileApply,

	PowerLimit,

	ChargeLimit,

	KeyboardLighting,

	LogoLight,

	Lightbar,

	GpuModeSwitch,

	FanRpmRead,

	FanCurveRead,

	FanCurveWrite,

	FnLock,

	Touchpad,

	OsdToggle,

	Temperature,

	RefreshRate,
}

internal enum FeatureSupport
{

	Supported,

	NotSupportedByThisBackend,

	Unknown,
}
