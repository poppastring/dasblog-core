using System;
using DasBlog.Services.AtProto.Interfaces;
using Microsoft.Extensions.Logging;

namespace DasBlog.Managers
{
	internal static class AtprotoPublicationNotification
	{
		public static void Enqueue(IAtprotoPublicationQueue queue, ILogger logger, string entryId, bool deleted,
			bool publishToBluesky, bool standardSiteEnabled)
		{
			if (!deleted && !publishToBluesky && !standardSiteEnabled) return;
			try { queue.Enqueue(entryId, deleted); }
			catch (Exception ex) { logger.LogError(ex, "Unable to queue ATProto publication for entry {EntryId}; the local change was saved.", entryId); }
		}
	}
}
