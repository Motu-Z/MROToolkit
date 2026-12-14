using System;

namespace MROToolkit.Hardware;

public sealed class ModelRegistryDataException : Exception
{
	public ModelRegistryDataException(string message)
		: base(message)
	{
	}
}
