using System;
using System.Net;
using System.Net.Http;
using DasBlog.Services.ActivityLogs;
using Microsoft.Extensions.Logging;

namespace DasBlog.Services.AtProto
{
	public sealed class AtprotoPublicationScheduledException : InvalidOperationException
	{
		public AtprotoPublicationScheduledException() : base("The post is scheduled for a future date and will be retried after publication.") { }
	}

	public sealed class AtprotoRequestException : HttpRequestException
	{
		public AtprotoRequestException(string operation, HttpStatusCode statusCode, string errorCode)
			: base($"AT Protocol {operation} failed with HTTP {(int)statusCode}" +
				(errorCode == null ? "." : $" ({errorCode})."), null, statusCode)
		{
			Operation = operation;
			ErrorCode = errorCode;
		}

		public string Operation { get; }
		public string ErrorCode { get; }
	}

	public static class AtprotoDiagnostics
	{
		public static string Describe(Exception exception)
		{
			if (exception is AtprotoRequestException request)
			{
				return $"{request.Operation}, HTTP {(int)request.StatusCode.Value}" +
					(request.ErrorCode == null ? string.Empty : $", {request.ErrorCode}");
			}
			if (exception is HttpRequestException http)
			{
				return http.StatusCode.HasValue ? $"HTTP {(int)http.StatusCode.Value}" : $"HTTP transport error: {http.HttpRequestError}";
			}
			if (exception is InvalidOperationException invalid)
			{
				return invalid.Message switch
				{
					"Save valid feed settings and connect a Bluesky account before publishing its declaration." => "Save the feed settings and connect Bluesky before publishing",
					"The feed URI must belong to the connected account." => "The feed belongs to a different Bluesky account",
					"The feed record already points to a different service; it was not changed." => "The feed record points to a different service; it was not changed",
					"The feed record points to a different service; it was not deleted." => "The feed record points to a different service; it was not deleted",
					"The post already references a different Bluesky post. Clear that URI before enabling automatic publication." => "The post references a different Bluesky record",
					"The post already references a different Standard.site document. Clear that URI before enabling automatic publication." => "The post references a different Standard.site document",
					_ => exception.GetType().Name
				};
			}
			return exception.GetType().Name;
		}

		public static void LogFailure(ILogger logger, string operation, Exception exception)
		{
			logger.LogError(new EventDataItem(EventCodes.Error, null, "{0}: {1}", operation, Describe(exception)));
		}
	}
}
