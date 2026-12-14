namespace PawnIO;

internal enum FMaxCapability
{
	// 该代号既没有读命令也没有写命令（SummitRidge / PinnacleRidge / Colfax / Rome / Undefined ...）。
	None = 0,
	// 只有 Get（Set id = 0）：**只读**。
	ReadOnly = 1,
	// Get + Set 都有：可读可写，写后能回读校验。
	ReadWrite = 2,
	// 只有 Set、没有 Get（ShimadaPeak, Zen5）：**可写，但无法回读校验**。
	WriteNoReadback = 3
}
