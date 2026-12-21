using System.Threading;
using System.Threading.Tasks;
using DasBlog.Services.ConfigFile;

namespace DasBlog.Services.AtProto
{
	public interface IAtprotoPublicationProcessor
	{
		Task EnsureStandardSitePublicationAsync(SiteConfig siteConfig, MetaTags metaTags, CancellationToken cancellationToken);
		Task ProcessAsync(string entryId, bool deleted, CancellationToken cancellationToken);
	}

	public interface IAtprotoPublicationQueue
	{
		void Enqueue(string entryId, bool deleted);
	}
}
