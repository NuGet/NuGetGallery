using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Xunit;

namespace NuGetGallery.FunctionalTests
{
    public class FunctionalPublishingKeyProviderFacts
    {
        [Fact]
        public async Task ExchangesTheSelectedIdentityAndReturnsTheKeyInMemory()
        {
            var context = new TestContext();
            context.SendAsync = async request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("https://gallery.example/api/v2/token", request.RequestUri.AbsoluteUri);
                Assert.Equal("Bearer", request.Headers.Authorization.Scheme);
                Assert.Equal("test-entra-token", request.Headers.Authorization.Parameter);
                Assert.NotEmpty(request.Headers.UserAgent);
                Assert.Equal("application/json", request.Content.Headers.ContentType.MediaType);
                using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync());
                Assert.Equal(context.Identity.PolicyUsername, body.RootElement.GetProperty("username").GetString());
                Assert.Equal("ApiKey", body.RootElement.GetProperty("tokenType").GetString());
                return context.CreateResponse();
            };

            var key = await context.AcquireAsync();

            Assert.Equal("test-publishing-key", key.ApiKey);
            Assert.Equal(context.Now.AddHours(1), key.Expires);
            Assert.Equal(1, context.CredentialCalls);
            Assert.Equal(1, context.ExchangeCalls);
        }

        [Theory]
        [InlineData("http://gallery.example")]
        [InlineData("https://unapproved.example")]
        public async Task RejectsUnsafeDestinationsBeforeAcquiringCredentials(string destination)
        {
            var context = new TestContext();

            await Assert.ThrowsAsync<InvalidOperationException>(() => context.AcquireAsync(destination));

            Assert.Equal(0, context.CredentialCalls);
            Assert.Equal(0, context.ExchangeCalls);
        }

        [Theory]
        [InlineData("not-json test-publishing-key")]
        [InlineData("{\"tokenType\":\"ApiKey\",\"apiKey\":\"test-publishing-key\",\"expires\":\"2030-01-01T00:00:00Z\"}")]
        public async Task RejectsInvalidResponsesWithoutLeakingOrRetrying(string responseBody)
        {
            var context = new TestContext();
            context.SendAsync = request => Task.FromResult(context.CreateResponse(responseBody));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => context.AcquireAsync());

            Assert.DoesNotContain("test-publishing-key", exception.ToString());
            Assert.DoesNotContain("test-entra-token", exception.ToString());
            Assert.Equal(1, context.ExchangeCalls);
        }

        [Fact]
        public async Task RejectsHttpFailuresWithoutLeakingResponseBodiesOrRetrying()
        {
            var context = new TestContext();
            context.SendAsync = request => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("test-entra-token test-publishing-key")
            });

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => context.AcquireAsync());

            Assert.Contains("HTTP 401", exception.Message);
            Assert.DoesNotContain("test-entra-token", exception.ToString());
            Assert.DoesNotContain("test-publishing-key", exception.ToString());
            Assert.Equal(1, context.ExchangeCalls);
        }

        [Fact]
        public async Task DoesNotRetryAmbiguousExchangeFailures()
        {
            var context = new TestContext();
            context.SendAsync = request => Task.FromException<HttpResponseMessage>(
                new OperationCanceledException("test-entra-token"));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => context.AcquireAsync());

            Assert.DoesNotContain("test-entra-token", exception.ToString());
            Assert.Equal(1, context.ExchangeCalls);
        }

        [Fact]
        public async Task InitializesSixRolesAndPreservesOtherCredentials()
        {
            var context = new TestContext();
            var configuration = CreateConfiguration(context);

            await configuration.InitializePublishingKeysAsync();

            Assert.Equal(Enumerable.Range(1, 6).Select(index => $"role-key-{index}"), GetPublishingKeys(configuration));
            Assert.Equal(context.Now.AddMinutes(54), configuration.PublishingKeysExpire);
            AssertOtherCredentialsUnchanged(configuration);
            Assert.Equal(6, context.CredentialCalls);
            Assert.Equal(6, context.ExchangeCalls);
            Assert.Equal(new[]
            {
                context.Settings.Account.ManagedIdentityClientId,
                context.Settings.AdminOrganization.ManagedIdentityClientId,
                context.Settings.CollaboratorOrganization.ManagedIdentityClientId,
                context.Settings.AccountPush.ManagedIdentityClientId,
                context.Settings.AccountPushVersion.ManagedIdentityClientId,
                context.Settings.AccountUnlist.ManagedIdentityClientId
            }, context.ClientIds);
        }

        [Fact]
        public async Task SharesInitializationAndDoesNotPublishPartialKeys()
        {
            var context = new TestContext();
            var configuration = CreateConfiguration(context);
            var successfulResponse = context.SendAsync;
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            context.SendAsync = async request =>
            {
                await gate.Task;
                return await successfulResponse(request);
            };

            var first = configuration.InitializePublishingKeysAsync();
            var second = configuration.InitializePublishingKeysAsync();
            Assert.Same(first, second);
            Assert.All(GetPublishingKeys(configuration), key => Assert.Null(key));
            AssertOtherCredentialsUnchanged(configuration);
            gate.SetResult(true);
            await Task.WhenAll(first, second);
            await configuration.InitializePublishingKeysAsync();

            Assert.Equal(6, context.ExchangeCalls);
            Assert.Equal(Enumerable.Range(1, 6).Select(index => $"role-key-{index}"), GetPublishingKeys(configuration));
        }

        [Fact]
        public async Task SharesPublishingKeysAcrossIndependentConfigurations()
        {
            var directory = Directory.CreateTempSubdirectory("gallery-publishing-");
            try
            {
                var context = new TestContext();
                var first = CreateConfiguration(context, directory.FullName);
                var second = CreateConfiguration(context, directory.FullName);
                var successfulResponse = context.SendAsync;
                var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                context.SendAsync = async request =>
                {
                    await gate.Task;
                    return await successfulResponse(request);
                };

                var firstInitialization = first.InitializePublishingKeysAsync();
                var secondInitialization = second.InitializePublishingKeysAsync();
                Assert.All(GetPublishingKeys(first), key => Assert.Null(key));
                Assert.All(GetPublishingKeys(second), key => Assert.Null(key));
                gate.SetResult(true);
                await Task.WhenAll(firstInitialization, secondInitialization);
                var third = CreateConfiguration(context, directory.FullName);
                await third.InitializePublishingKeysAsync();

                Assert.Equal(6, context.CredentialCalls);
                Assert.Equal(6, context.ExchangeCalls);
                Assert.Equal(GetPublishingKeys(first), GetPublishingKeys(second));
                Assert.Equal(GetPublishingKeys(first), GetPublishingKeys(third));
                Assert.Equal(first.PublishingKeysExpire, third.PublishingKeysExpire);
                AssertOtherCredentialsUnchanged(second);
                Assert.Equal(6, directory.GetFiles().Length);
                Assert.All(directory.GetFiles(), file =>
                {
                    var contents = Encoding.UTF8.GetString(File.ReadAllBytes(file.FullName));
                    Assert.DoesNotContain("role-key-", contents);
                    Assert.DoesNotContain("test-entra-token", contents);
                });
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [Fact]
        public async Task SharesPublishingKeysAcrossTestProcesses()
        {
            const string workerVariable = "GALLERY_PUBLISHING_KEY_TEST_DIRECTORY";
            var workerDirectory = Environment.GetEnvironmentVariable(workerVariable);
            if (workerDirectory != null)
            {
                var context = new TestContext();
                var configuration = CreateConfiguration(context, workerDirectory);
                context.SendAsync = async request =>
                {
                    using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync());
                    var username = body.RootElement.GetProperty("username").GetString();
                    using var marker = new FileStream(Path.Combine(workerDirectory, $"{username}.exchange"), FileMode.CreateNew);
                    await Task.Delay(100);
                    return context.CreateResponse(JsonSerializer.Serialize(new
                    {
                        tokenType = "ApiKey",
                        apiKey = $"role-key-{username}",
                        expires = context.Now.AddHours(1)
                    }));
                };

                await configuration.InitializePublishingKeysAsync();
                Assert.All(GetPublishingKeys(configuration), key => Assert.False(string.IsNullOrEmpty(key)));
                return;
            }

            var directory = Directory.CreateTempSubdirectory("gallery-publishing-processes-");
            try
            {
                await Task.WhenAll(RunWorkerAsync(), RunWorkerAsync());
                Assert.Equal(6, directory.GetFiles("*.exchange").Length);

                async Task RunWorkerAsync()
                {
                    var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    startInfo.ArgumentList.Add("vstest");
                    startInfo.ArgumentList.Add(typeof(FunctionalPublishingKeyProviderFacts).Assembly.Location);
                    startInfo.ArgumentList.Add($"/TestCaseFilter:FullyQualifiedName={typeof(FunctionalPublishingKeyProviderFacts).FullName}.{nameof(SharesPublishingKeysAcrossTestProcesses)}");
                    startInfo.Environment[workerVariable] = directory.FullName;
                    using var process = Process.Start(startInfo);
                    var output = process.StandardOutput.ReadToEndAsync();
                    var error = process.StandardError.ReadToEndAsync();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
                    try
                    {
                        await process.WaitForExitAsync(timeout.Token);
                    }
                    finally
                    {
                        if (!process.HasExited) { process.Kill(entireProcessTree: true); }
                    }

                    Assert.True(process.ExitCode == 0, await output + await error);
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [Fact]
        public async Task SharesExchangeFailuresWithoutRetryingOrPublishingPartialKeys()
        {
            var directory = Directory.CreateTempSubdirectory("gallery-publishing-");
            try
            {
                var context = new TestContext();
                var first = CreateConfiguration(context, directory.FullName);
                var second = CreateConfiguration(context, directory.FullName);
                var successfulResponse = context.SendAsync;
                context.SendAsync = request => context.ExchangeCalls == 6
                    ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized))
                    : successfulResponse(request);

                await Assert.ThrowsAsync<InvalidOperationException>(() => first.InitializePublishingKeysAsync());
                await Assert.ThrowsAsync<InvalidOperationException>(() => second.InitializePublishingKeysAsync());

                Assert.Equal(6, context.CredentialCalls);
                Assert.Equal(6, context.ExchangeCalls);
                Assert.All(GetPublishingKeys(first), key => Assert.Null(key));
                Assert.All(GetPublishingKeys(second), key => Assert.Null(key));
                Assert.Null(second.PublishingKeysExpire);
                AssertOtherCredentialsUnchanged(second);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [Fact]
        public async Task RejectsExpiredSharedKeysWithoutRepeatingExchanges()
        {
            var directory = Directory.CreateTempSubdirectory("gallery-publishing-");
            try
            {
                var context = new TestContext();
                var first = CreateConfiguration(context, directory.FullName);
                await first.InitializePublishingKeysAsync();
                context.Now = context.Now.AddHours(2);
                var second = CreateConfiguration(context, directory.FullName);

                await Assert.ThrowsAsync<InvalidOperationException>(() => second.InitializePublishingKeysAsync());

                Assert.Equal(6, context.CredentialCalls);
                Assert.Equal(6, context.ExchangeCalls);
                Assert.All(GetPublishingKeys(second), key => Assert.Null(key));
                AssertOtherCredentialsUnchanged(second);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [Fact]
        public async Task CachesFailuresAndDoesNotFallBackToStoredOrPartialKeys()
        {
            var context = new TestContext();
            var configuration = CreateConfiguration(context);
            var successfulResponse = context.SendAsync;
            context.SendAsync = request => context.ExchangeCalls == 6
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized))
                : successfulResponse(request);

            var first = configuration.InitializePublishingKeysAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => first);
            var second = configuration.InitializePublishingKeysAsync();
            Assert.Same(first, second);
            await Assert.ThrowsAsync<InvalidOperationException>(() => second);

            Assert.Equal(6, context.ExchangeCalls);
            Assert.All(GetPublishingKeys(configuration), key => Assert.Null(key));
            Assert.Null(configuration.PublishingKeysExpire);
            AssertOtherCredentialsUnchanged(configuration);
        }

        [Fact]
        public async Task ValidatesAllRolesBeforeAnyCredentialAcquisition()
        {
            var context = new TestContext();
            var configuration = CreateConfiguration(context);
            context.Settings.AccountUnlist.ManagedIdentityClientId = "invalid";

            await Assert.ThrowsAsync<InvalidOperationException>(() => configuration.InitializePublishingKeysAsync());

            Assert.Equal(0, context.CredentialCalls);
            Assert.Equal(0, context.ExchangeCalls);
            Assert.All(GetPublishingKeys(configuration), key => Assert.Null(key));
            Assert.Equal("test-password", configuration.Account.Password);
        }

        [Fact]
        public async Task RejectsSharedIdentityForDifferentlyScopedRolesBeforeAcquiringCredentials()
        {
            var context = new TestContext();
            var configuration = CreateConfiguration(context);
            context.Settings.AccountPush.ManagedIdentityClientId = context.Settings.Account.ManagedIdentityClientId;

            await Assert.ThrowsAsync<InvalidOperationException>(() => configuration.InitializePublishingKeysAsync());

            Assert.Equal(0, context.CredentialCalls);
            Assert.Equal(0, context.ExchangeCalls);
            Assert.All(GetPublishingKeys(configuration), key => Assert.Null(key));
            AssertOtherCredentialsUnchanged(configuration);
        }

        [Fact]
        public async Task RejectsDuplicateReturnedKeysWithoutPublishingThem()
        {
            var context = new TestContext();
            var configuration = CreateConfiguration(context);
            context.SendAsync = request => Task.FromResult(context.CreateResponse());

            await Assert.ThrowsAsync<InvalidOperationException>(() => configuration.InitializePublishingKeysAsync());

            Assert.Equal(6, context.ExchangeCalls);
            Assert.All(GetPublishingKeys(configuration), key => Assert.Null(key));
            AssertOtherCredentialsUnchanged(configuration);
        }

        [Fact]
        public async Task RejectsMissingTrustedPublishingWithoutFallingBackToStoredKeys()
        {
            var context = new TestContext();
            var configuration = CreateConfiguration(context);
            configuration.TrustedPublishing = null;

            await Assert.ThrowsAsync<InvalidOperationException>(() => configuration.InitializePublishingKeysAsync());

            Assert.All(GetPublishingKeys(configuration), key => Assert.Null(key));
            Assert.Null(configuration.PublishingKeysExpire);
            AssertOtherCredentialsUnchanged(configuration);
            Assert.Equal(0, context.CredentialCalls);
            Assert.Equal(0, context.ExchangeCalls);
        }

        [Fact]
        public async Task PreservesSuppliedKeysForStandaloneLocalRuns()
        {
            var context = new TestContext();
            var configuration = CreateConfiguration(context);
            configuration.ProductionBaseUrl = "https://localhost";
            configuration.TrustedPublishing = null;
            var originalKeys = GetPublishingKeys(configuration);

            await configuration.InitializePublishingKeysAsync();

            Assert.Equal(originalKeys, GetPublishingKeys(configuration));
            AssertOtherCredentialsUnchanged(configuration);
            Assert.Null(configuration.PublishingKeysExpire);
            Assert.Equal(0, context.CredentialCalls);
            Assert.Equal(0, context.ExchangeCalls);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RejectsMissingLocalKeysWithoutAcquiringCredentials(bool scopedKey)
        {
            var context = new TestContext();
            var configuration = CreateConfiguration(context);
            configuration.ProductionBaseUrl = "https://localhost";
            configuration.TrustedPublishing = null;
            if (scopedKey)
            {
                configuration.Account.ApiKeyUnlist = null;
            }
            else
            {
                configuration.CollaboratorOrganization.ApiKey = null;
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() => configuration.InitializePublishingKeysAsync());

            Assert.Equal(0, context.CredentialCalls);
            Assert.Equal(0, context.ExchangeCalls);
            AssertOtherCredentialsUnchanged(configuration);
        }

        private static GalleryConfiguration CreateConfiguration(TestContext context, string cacheDirectory = null)
        {
            var identities = Enumerable.Range(1, 6).Select(index => new TrustedPublishingSettings.PublishingIdentitySettings
            {
                ManagedIdentityClientId = $"00000000-0000-0000-0000-{index:D12}",
                PolicyUsername = $"PolicyCreator{index}"
            }).ToArray();
            context.Settings.Account = identities[0];
            context.Settings.AdminOrganization = identities[1];
            context.Settings.CollaboratorOrganization = identities[2];
            context.Settings.AccountPush = identities[3];
            context.Settings.AccountPushVersion = identities[4];
            context.Settings.AccountUnlist = identities[5];
            context.SendAsync = async request =>
            {
                using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync());
                Assert.Equal($"PolicyCreator{context.ExchangeCalls}", body.RootElement.GetProperty("username").GetString());
                return context.CreateResponse(JsonSerializer.Serialize(new
                {
                    tokenType = "ApiKey",
                    apiKey = $"role-key-{context.ExchangeCalls}",
                    expires = context.Now.AddMinutes(60 - context.ExchangeCalls)
                }));
            };
            return new GalleryConfiguration(context.CreateProvider(verifyIdentity: false), cacheDirectory)
            {
                Slot = "production",
                ProductionBaseUrl = "https://gallery.example",
                TrustedPublishing = context.Settings,
                Account = new GalleryConfiguration.AccountConfiguration
                {
                    ApiKey = "stored-account-key",
                    ApiKeyPush = "stored-push-key",
                    ApiKeyPushVersion = "stored-push-version-key",
                    ApiKeyUnlist = "stored-unlist-key",
                    Password = "test-password",
                    ApiKeyStage = "stored-account-stage-key",
                    ApiKeyStagePattern = "stored-stage-pattern-key"
                },
                AdminOrganization = new GalleryConfiguration.OrganizationConfiguration { ApiKey = "stored-admin-key", ApiKeyStage = "stored-admin-stage-key" },
                CollaboratorOrganization = new GalleryConfiguration.OrganizationConfiguration { ApiKey = "stored-collaborator-key", ApiKeyStage = "stored-collaborator-stage-key" }
            };
        }

        private static void AssertOtherCredentialsUnchanged(GalleryConfiguration configuration)
        {
            Assert.Equal("test-password", configuration.Account.Password);
            Assert.Equal("stored-account-stage-key", configuration.Account.ApiKeyStage);
            Assert.Equal("stored-stage-pattern-key", configuration.Account.ApiKeyStagePattern);
            Assert.Equal("stored-admin-stage-key", configuration.AdminOrganization.ApiKeyStage);
            Assert.Equal("stored-collaborator-stage-key", configuration.CollaboratorOrganization.ApiKeyStage);
        }

        private static string[] GetPublishingKeys(GalleryConfiguration configuration)
        {
            return new[]
            {
                configuration.Account.ApiKey,
                configuration.AdminOrganization.ApiKey,
                configuration.CollaboratorOrganization.ApiKey,
                configuration.Account.ApiKeyPush,
                configuration.Account.ApiKeyPushVersion,
                configuration.Account.ApiKeyUnlist
            };
        }

        private sealed class TestContext
        {
            public DateTimeOffset Now { get; set; } = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
            public TrustedPublishingSettings Settings { get; } = new TrustedPublishingSettings
            {
                Environment = "Dev",
                Audience = "11111111-1111-1111-1111-111111111111",
                AllowedGalleryHosts = new[] { "gallery.example" }
            };
            public TrustedPublishingSettings.PublishingIdentitySettings Identity { get; } = new TrustedPublishingSettings.PublishingIdentitySettings
            {
                ManagedIdentityClientId = "22222222-2222-2222-2222-222222222222",
                PolicyUsername = "TestPolicyCreator"
            };
            public int CredentialCalls { get; private set; }
            public int ExchangeCalls { get; private set; }
            public List<string> ClientIds { get; } = new List<string>();
            public Func<HttpRequestMessage, Task<HttpResponseMessage>> SendAsync { get; set; }

            public Task<FunctionalPublishingKeyProvider.PublishingKey> AcquireAsync(string destination = "https://gallery.example")
            {
                return CreateProvider().AcquireAsync(
                    FunctionalPublishingKeyProvider.ValidateConfiguration(Settings, Identity, destination));
            }

            public FunctionalPublishingKeyProvider CreateProvider(bool verifyIdentity = true)
            {
                return new FunctionalPublishingKeyProvider(clientId =>
                {
                    CredentialCalls++;
                    ClientIds.Add(clientId);
                    if (verifyIdentity) { Assert.Equal(Identity.ManagedIdentityClientId, clientId); }
                    return new TestCredential(this);
                }, () => new HttpClient(new TestHandler(this)), () => Now);
            }

            public HttpResponseMessage CreateResponse(string body = null)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body ?? JsonSerializer.Serialize(new
                    {
                        tokenType = "ApiKey",
                        apiKey = "test-publishing-key",
                        expires = Now.AddHours(1)
                    }), Encoding.UTF8, "application/json")
                };
            }

            private sealed class TestCredential : TokenCredential
            {
                private readonly TestContext _context;

                public TestCredential(TestContext context)
                {
                    _context = context;
                }

                public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
                {
                    throw new NotSupportedException();
                }

                public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
                {
                    Assert.Equal(new[] { _context.Settings.Audience }, requestContext.Scopes);
                    return new ValueTask<AccessToken>(new AccessToken("test-entra-token", _context.Now.AddHours(1)));
                }
            }

            private sealed class TestHandler : HttpMessageHandler
            {
                private readonly TestContext _context;

                public TestHandler(TestContext context)
                {
                    _context = context;
                }

                protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                {
                    _context.ExchangeCalls++;
                    return _context.SendAsync == null
                        ? Task.FromResult(_context.CreateResponse())
                        : _context.SendAsync(request);
                }
            }
        }
    }
}