using System.Threading;
using System.Threading.Tasks;

namespace DasBlog.Web.Services.Interfaces
{
	public interface IAtProtoReplyFilterProvider
	{
		Task<AtProtoReplyFilter> GetReplyFilterAsync(CancellationToken cancellationToken);
	}
}
