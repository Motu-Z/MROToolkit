using System;

namespace MROToolkit.Display;

internal static class BrightnessDiagnosticsState
{
	private static readonly object Gate = new object();

	private static DateTime _lastReadUtc = DateTime.MinValue;

	private static string _lastReadSource = string.Empty;

	private static bool _lastReadOk;

	private static string _lastReadReason = string.Empty;

	private static DateTime _lastWriteUtc = DateTime.MinValue;

	private static int _lastWriteRequested = -1;

	private static int _lastWriteApplied = -1;

	private static bool _lastWriteOk;

	internal static DateTime LastReadUtc
	{
		get
		{
			lock (Gate)
			{
				return _lastReadUtc;
			}
		}
	}

	internal static string LastReadSource
	{
		get
		{
			lock (Gate)
			{
				return _lastReadSource;
			}
		}
	}

	internal static bool LastReadOk
	{
		get
		{
			lock (Gate)
			{
				return _lastReadOk;
			}
		}
	}

	internal static string LastReadReason
	{
		get
		{
			lock (Gate)
			{
				return _lastReadReason;
			}
		}
	}

	internal static DateTime LastWriteUtc
	{
		get
		{
			lock (Gate)
			{
				return _lastWriteUtc;
			}
		}
	}

	internal static int LastWriteRequested
	{
		get
		{
			lock (Gate)
			{
				return _lastWriteRequested;
			}
		}
	}

	internal static int LastWriteApplied
	{
		get
		{
			lock (Gate)
			{
				return _lastWriteApplied;
			}
		}
	}

	internal static bool LastWriteOk
	{
		get
		{
			lock (Gate)
			{
				return _lastWriteOk;
			}
		}
	}

	internal static void NoteRead(bool ok, string source, string reason)
	{
		lock (Gate)
		{
			_lastReadUtc = DateTime.UtcNow;
			_lastReadOk = ok;
			_lastReadSource = source ?? string.Empty;
			_lastReadReason = reason ?? string.Empty;
		}
	}

	internal static void NoteWrite(bool ok, int requested, int applied)
	{
		lock (Gate)
		{
			_lastWriteUtc = DateTime.UtcNow;
			_lastWriteOk = ok;
			_lastWriteRequested = requested;
			_lastWriteApplied = applied;
		}
	}
}
