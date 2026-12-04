// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Data.Entity.Core.Common;
using System.Data.Entity.Infrastructure;
using System.Data.Entity.SqlServer;
using System.Data.SqlClient;
using System.Threading.Tasks;
using Autofac;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NuGet.Jobs.Configuration;
using NuGet.Services.GitHub.Ingest;
using NuGet.Services.KeyVault;
using NuGetGallery;
using Xunit;

namespace GitHubVulnerabilities2Db.Facts
{
    public class JobServicesFacts
    {
        [Fact]
        public void SharesTheEntityContextWithinTheJobScope()
        {
            var builder = new ContainerBuilder();
            var injector = new Mock<ICachingSecretInjector>();
            injector.Setup(x => x.InjectAsync(It.IsAny<string>(), It.IsAny<ILogger>()))
                .ReturnsAsync((string value, ILogger logger) => value);
            var options = new Mock<IOptionsSnapshot<GalleryDbConfiguration>>();
            options.Setup(x => x.Value).Returns(new GalleryDbConfiguration
            {
                ConnectionString = "Data Source=localhost;Initial Catalog=Gallery;Integrated Security=True"
            });
            var services = new Mock<IServiceProvider>();
            services.Setup(x => x.GetService(typeof(ICachingSecretInjector))).Returns(injector.Object);
            services.Setup(x => x.GetService(typeof(IOptionsSnapshot<GalleryDbConfiguration>))).Returns(options.Object);

            using (var job = new TestJob())
            {
                job.RegisterDatabase<GalleryDbConfiguration>(services.Object, testConnection: false);
                job.ConfigureIngestion(builder);
                builder.RegisterInstance(NullLoggerFactory.Instance).As<ILoggerFactory>();
                builder.RegisterGeneric(typeof(Logger<>)).As(typeof(ILogger<>));

                using (var container = builder.Build())
                using (var firstScope = container.BeginLifetimeScope())
                using (var secondScope = container.BeginLifetimeScope())
                {
                    Assert.NotNull(firstScope.Resolve<IVulnerabilityWriter>());
                    var context = firstScope.Resolve<IEntitiesContext>();
                    Assert.Same(context, firstScope.Resolve<IEntitiesContext>());
                    Assert.NotSame(context, secondScope.Resolve<IEntitiesContext>());
                }
            }
        }

        [Fact]
        public void ResolvesTheVulnerabilityWriterWithoutGalleryPackageServices()
        {
            var builder = new ContainerBuilder();
            using (var job = new TestJob())
            {
                job.ConfigureIngestion(builder);
                builder.RegisterInstance(Mock.Of<IEntitiesContext>()).As<IEntitiesContext>();
                builder.RegisterInstance(NullLoggerFactory.Instance).As<ILoggerFactory>();
                builder.RegisterGeneric(typeof(Logger<>)).As(typeof(ILogger<>));

                using (var container = builder.Build())
                {
                    Assert.NotNull(container.Resolve<IVulnerabilityWriter>());
                    Assert.IsType<PackageBatchUpdateService>(container.Resolve<IPackageBatchUpdateService>());
                }
            }
        }

        [Fact]
        public async Task SuspensionFlowsAcrossAwaitAndIsRestored()
        {
            Assert.False(EntitiesConfiguration.SuspendExecutionStrategy);
            using (new SuspendDbExecutionStrategy())
            {
                await Task.Yield();
                Assert.True(EntitiesConfiguration.SuspendExecutionStrategy);
                Assert.True(await Task.Run(() => EntitiesConfiguration.SuspendExecutionStrategy));
            }

            Assert.False(EntitiesConfiguration.SuspendExecutionStrategy);
        }

        [Fact]
        public void UsesNonRetryingSqlStrategyDuringTransactions()
        {
            using (var connection = new SqlConnection("Data Source=localhost;Initial Catalog=Gallery;Integrated Security=True"))
            using (var context = new EntitiesContext(connection, readOnly: false))
            {
                Assert.IsType<SqlAzureExecutionStrategy>(DbProviderServices.GetExecutionStrategy(connection));

                using (new SuspendDbExecutionStrategy())
                {
                    Assert.IsType<DefaultExecutionStrategy>(DbProviderServices.GetExecutionStrategy(connection));
                }

                Assert.IsType<SqlAzureExecutionStrategy>(DbProviderServices.GetExecutionStrategy(connection));
            }
        }

        private class TestJob : Job
        {
            public void ConfigureIngestion(ContainerBuilder builder)
            {
                ConfigureIngestionServices(builder);
            }
        }
    }
}
