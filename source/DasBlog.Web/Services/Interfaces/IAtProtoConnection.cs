using System.Threading;
using System.Threading.Tasks;

namespace DasBlog.Web.Services.Interfaces
{
	public interface IAtProtoConnection
	{
		Task<AtProtoSession> ConnectAsync(CancellationToken cancellationToken);
	}
}
