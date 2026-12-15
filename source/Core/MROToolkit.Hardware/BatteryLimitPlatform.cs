//

//    必须在入口**先做平台校验**：非宝龙达 ⇒ 打印“非宝龙达，未做任何操作”并 return，

//

using System;
using Microsoft.Win32;

namespace MROToolkit.Hardware;

internal static class BatteryLimitPlatform
{

	internal static string BoardProduct()
	{

		return BoardWhitelist.ReadBoardProduct();
	}

	internal static bool IsBaolongdaMachine()
	{
		BoardWhitelist.BoardProductEvidence evidence = BoardWhitelist.GetBoardProductEvidence();
		bool match = BoardWhitelist.Matches(evidence.Product);
		BoardWhitelist.LogEvidence(evidence, match);
		return match;
	}

	internal static void LogRejected(string command)
	{
		BoardWhitelist.BoardProductEvidence evidence = BoardWhitelist.GetBoardProductEvidence();
		string board = evidence.Product;
		string text = "[" + command + "] ⛔ 非宝龙达（board=" + (board.Length == 0 ? "(读不到)" : board)
			+ " · src=" + (evidence.Source.Length == 0 ? "(无)" : evidence.Source)
			+ "）⇒ **未做任何操作**（0 读 0 写；不碰 EC/PawnIO/驱动）";
		try { Console.WriteLine(text); } catch { }
		try { Logger.WriteLine(text); } catch { }
	}
}
