using System;
using System.Threading;
using System.Threading.Tasks;

namespace DasBlog.Web.Services.Interfaces
{
	public interface IAtProtoOAuthConnection
	{
		object Metadata();
		Task<(Uri StartUri, string Correlation)> BeginAsync(string handle, CancellationToken cancellationToken);
		Task<string> CompleteAsync(string state, string correlation, string callback, CancellationToken cancellationToken);
		Task DisconnectAsync(CancellationToken cancellationToken);
	}
}
