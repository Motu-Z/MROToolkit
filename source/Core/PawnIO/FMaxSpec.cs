namespace PawnIO;

internal readonly record struct FMaxSpec(
	uint GetCommand,
	uint SetCommand,
	uint MailboxCommand,
	uint MailboxResponse,
	uint MailboxArgument,
	uint ReadArgument)
{
	internal FMaxCapability Capability
	{
		get
		{
			if (GetCommand == 0)
			{
				return (SetCommand == 0) ? FMaxCapability.None : FMaxCapability.WriteNoReadback;
			}
			return (SetCommand == 0) ? FMaxCapability.ReadOnly : FMaxCapability.ReadWrite;
		}
	}
}
