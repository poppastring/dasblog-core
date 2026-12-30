using System.Threading;
using System.Threading.Tasks;
using DasBlog.Services.ConfigFile;

namespace DasBlog.Services.AtProto.Interfaces
{
	public interface IAtprotoPublicationProcessor
	{
		Task EnsureStandardSitePublicationAsync(SiteConfig siteConfig, MetaTags metaTags, CancellationToken cancellationToken);
		Task ProcessAsync(string entryId, bool deleted, CancellationToken cancellationToken);
	}
}
