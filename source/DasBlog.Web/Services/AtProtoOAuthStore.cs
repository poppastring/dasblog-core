using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DasBlog.Services.FileManagement;
using DasBlog.Services.FileManagement.Interfaces;
using idunno.AtProto.Authentication;
using Microsoft.AspNetCore.DataProtection;

namespace DasBlog.Web.Services
{
	public sealed class AtProtoOAuthStore
	{
		private readonly string directory;
		private readonly IDataProtector protector;
		private readonly IAtomicFileWriter writer;
		private readonly object sync = new();
		private OAuthClientSigningKey signingKey;

		public AtProtoOAuthStore(IDasBlogPathResolver paths, IDataProtectionProvider protection, IAtomicFileWriter writer)
		{
			directory = Path.Combine(paths.ContentFolderPath, ".atproto", "oauth");
			protector = protection.CreateProtector("DasBlog.AtProto.OAuth.v1");
			this.writer = writer;
		}

		public OAuthClientSigningKey GetSigningKey()
		{
			lock (sync)
			{
				if (signingKey != null) return signingKey;
				var path = Path.Combine(directory, "client-key.dat");
				string pem;
				if (File.Exists(path))
				{
					pem = protector.Unprotect(File.ReadAllText(path));
				}
				else
				{
					using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
					pem = key.ExportPkcs8PrivateKeyPem();
					WriteProtected(path, pem);
				}
				signingKey = OAuthClientSigningKey.FromPem(pem);
				return signingKey;
			}
		}

		public DPoPAccessCredentials Load()
		{
			lock (sync)
			{
				var path = Path.Combine(directory, "session.dat");
				if (!File.Exists(path)) return null;
				var saved = JsonSerializer.Deserialize<SavedSession>(protector.Unprotect(File.ReadAllText(path)))
					?? throw new InvalidDataException("The Bluesky session is invalid.");
				return new DPoPAccessCredentials(new Uri(saved.Service), saved.AccessToken, saved.RefreshToken, saved.ProofKey, saved.Nonce)
				{
					OAuthClientId = saved.ClientId,
					RequestedScope = saved.Scope,
					ClientSigningKeyId = saved.SigningKeyId,
					DPoPNonces = saved.Nonces
				};
			}
		}

		public void Save(DPoPAccessCredentials credentials)
		{
			ArgumentNullException.ThrowIfNull(credentials);
			lock (sync)
			{
				var saved = new SavedSession(credentials.Service.AbsoluteUri, credentials.AccessJwt, credentials.RefreshToken,
					credentials.DPoPProofKey, credentials.DPoPNonce, credentials.OAuthClientId, credentials.RequestedScope,
					credentials.ClientSigningKeyId, credentials.DPoPNonces);
				WriteProtected(Path.Combine(directory, "session.dat"), JsonSerializer.Serialize(saved));
			}
		}

		public void Delete()
		{
			lock (sync)
			{
				File.Delete(Path.Combine(directory, "session.dat"));
			}
		}

		private void WriteProtected(string path, string value)
		{
			Directory.CreateDirectory(directory);
			var bytes = Encoding.UTF8.GetBytes(protector.Protect(value));
			writer.Write(path, stream => stream.Write(bytes));
		}

		private sealed record SavedSession(string Service, string AccessToken, string RefreshToken, string ProofKey,
			string Nonce, string ClientId, string Scope, string SigningKeyId, IReadOnlyDictionary<string, string> Nonces);
	}
}
