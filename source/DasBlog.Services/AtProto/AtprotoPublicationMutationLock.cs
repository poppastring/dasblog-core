namespace DasBlog.Services.AtProto
{
	public static class AtprotoPublicationMutationLock
	{
		// Acquire only around reloading and saving local entries, never around network calls.
		public static object SyncRoot { get; } = new();
	}
}
