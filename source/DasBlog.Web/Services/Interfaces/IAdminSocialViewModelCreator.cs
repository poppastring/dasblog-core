using System.Threading;
using System.Threading.Tasks;
using DasBlog.Web.Models.AdminViewModels;

namespace DasBlog.Web.Services.Interfaces
{
	public interface IAdminSocialViewModelCreator
	{
		Task PopulateAsync(DasBlogSettingsViewModel model, CancellationToken cancellationToken);
	}
}
