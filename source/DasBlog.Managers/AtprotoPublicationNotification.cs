using System;
using DasBlog.Services.AtProto;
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
			catch (Exception ex) { AtprotoDiagnostics.LogFailure(logger, "Unable to queue AT Protocol publication; the local change was saved", ex); }
		}
	}
}
