namespace DasBlog.Services.AtProto.Interfaces
{
	public interface IAtprotoPublicationQueue
	{
		void Enqueue(string entryId, bool deleted);
	}
}
