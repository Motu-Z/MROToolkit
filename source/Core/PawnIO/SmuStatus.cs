namespace PawnIO;

public enum SmuStatus : uint
{
	OK = 1u,
	Failed = 255u,
	UnknownCmd = 254u,
	CmdRejectedPrereq = 253u,
	CmdRejectedBusy = 252u,

	//      * Failed          = 命令发出去了、但 SMU 回了 0xFF（真失败）；

	//      SMU_Return_Unsupported 同值；这里只借用"不冲突"这一性质，不表示固件语义）。
	NotSupported = 249u
}
