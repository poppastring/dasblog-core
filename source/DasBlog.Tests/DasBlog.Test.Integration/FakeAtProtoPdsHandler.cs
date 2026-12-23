using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Web.Services;
using Microsoft.AspNetCore.WebUtilities;

namespace DasBlog.Test.Integration
{
	internal sealed class FakeAtProtoPdsHandler : HttpMessageHandler
	{
		private readonly Dictionary<string, (string Cid, JsonObject Value)> records = new();
		private int revision;
		public string AccountDid { get; set; } = "did:plc:abc";
		public string FailNextWriteCollection { get; set; }
		public Action AfterNextWrite { get; set; }
		public int RecordCount => records.Count;
		public int Creates { get; private set; }
		public int Updates { get; private set; }
		public int Deletes { get; private set; }
		public int BlobUploads { get; private set; }

		public JsonObject GetValue(string collection, string key) => records[collection + "/" + key].Value;

		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var path = request.RequestUri.AbsolutePath;
			if (path.EndsWith("/com.atproto.server.createSession", StringComparison.Ordinal))
			{
				return Json(HttpStatusCode.OK, new JsonObject { ["did"] = AccountDid, ["accessJwt"] = "test-token" });
			}
			if (request.Headers.Authorization?.ToString() != "Bearer test-token")
			{
				return Json(HttpStatusCode.Unauthorized, new JsonObject { ["error"] = "InvalidToken" });
			}
			if (path.EndsWith("/com.atproto.repo.uploadBlob", StringComparison.Ordinal))
			{
				var bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
				BlobUploads++;
				return Json(HttpStatusCode.OK, new JsonObject
				{
					["blob"] = new JsonObject
					{
						["$type"] = "blob", ["mimeType"] = request.Content.Headers.ContentType.MediaType,
						["size"] = bytes.Length, ["ref"] = new JsonObject { ["$link"] = "test-image-cid" }
					}
				});
			}
			if (path.EndsWith("/com.atproto.repo.getRecord", StringComparison.Ordinal))
			{
				var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
				var collection = query["collection"].ToString();
				var key = query["rkey"].ToString();
				if (!records.TryGetValue(collection + "/" + key, out var found))
				{
					return Json(HttpStatusCode.BadRequest, new JsonObject { ["error"] = "RecordNotFound" });
				}
				return Json(HttpStatusCode.OK, new JsonObject
				{
					["uri"] = $"at://{AccountDid}/{collection}/{key}", ["cid"] = found.Cid, ["value"] = found.Value.DeepClone()
				});
			}
			var body = await request.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
			var recordCollection = body["collection"].GetValue<string>();
			var recordKey = body["rkey"].GetValue<string>();
			var lookup = recordCollection + "/" + recordKey;
			if (path.EndsWith("/com.atproto.repo.deleteRecord", StringComparison.Ordinal))
			{
				if (!records.TryGetValue(lookup, out var existing) || body["swapRecord"]?.GetValue<string>() != existing.Cid)
					return Json(HttpStatusCode.BadRequest, new JsonObject { ["error"] = "InvalidSwap" });
				records.Remove(lookup);
				Deletes++;
				return Json(HttpStatusCode.OK, new JsonObject());
			}
			var create = path.EndsWith("/com.atproto.repo.createRecord", StringComparison.Ordinal);
			if (!create && !path.EndsWith("/com.atproto.repo.putRecord", StringComparison.Ordinal))
				throw new InvalidOperationException("Unexpected fake PDS request: " + path);
			if (recordCollection.StartsWith("site.standard.", StringComparison.Ordinal) && !AtProtoRecordKeys.IsTid(recordKey))
				return Json(HttpStatusCode.BadRequest, new JsonObject { ["error"] = "InvalidRecordKey" });
			if (FailNextWriteCollection == recordCollection)
			{
				FailNextWriteCollection = null;
				return Json(HttpStatusCode.ServiceUnavailable, new JsonObject { ["error"] = "TemporaryFailure" });
			}
			if (create && records.ContainsKey(lookup))
				return Json(HttpStatusCode.BadRequest, new JsonObject { ["error"] = "RecordAlreadyExists" });
			if (!create && (!records.TryGetValue(lookup, out var existingRecord) || body["swapRecord"]?.GetValue<string>() != existingRecord.Cid))
				return Json(HttpStatusCode.BadRequest, new JsonObject { ["error"] = "InvalidSwap" });
			var cid = "test-cid-" + ++revision;
			records[lookup] = (cid, body["record"].AsObject().DeepClone().AsObject());
			if (create) Creates++; else Updates++;
			var callback = AfterNextWrite;
			AfterNextWrite = null;
			callback?.Invoke();
			return Json(HttpStatusCode.OK, new JsonObject { ["uri"] = $"at://{AccountDid}/{lookup}", ["cid"] = cid });
		}

		private static HttpResponseMessage Json(HttpStatusCode status, JsonObject body) => new HttpResponseMessage(status) { Content = JsonContent.Create(body) };
	}
}
