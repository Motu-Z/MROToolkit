//
// 用途（两处）：
//   ① `L-Mechrevo.exe --smu-probe`（只读探针）打印"当前 limits / tctl / 两个时间窗"；
//   ② 30 系自定义模式 UI（`CustomModeForm`）判断「功耗时间窗（STAPM）」这一行**能不能显示**
//      —— 读不到当前值就**不建行**（铁律：不编数字）。
//

//    * Stapm / Slow / Fast 单位 W，TctlTemp 单位 ℃；

namespace PawnIO;

public sealed record SmuPowerSnapshot(
	float Stapm,
	float Fast,
	float Slow,
	float TctlTemp,
	int? StapmTimeSeconds,
	int? SlowTimeSeconds,
	uint TableVersion
);
