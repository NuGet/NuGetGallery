// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Threading.Tasks;
using Moq;
using NuGet.Services.Entities;
using NuGetGallery;
using Xunit;

namespace GitHubVulnerabilities2Db.Facts
{
    public class PackageBatchUpdateServiceFacts
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task UpdatesPackagesAndIndexesEachRegistrationOnce(bool updateIndex)
        {
            var firstRegistration = new PackageRegistration();
            var secondRegistration = new PackageRegistration();
            var packages = new[]
            {
                new Package { Key = 3, PackageRegistration = firstRegistration },
                new Package { Key = 1, PackageRegistration = firstRegistration },
                new Package { Key = 2, PackageRegistration = secondRegistration }
            };
            var database = new Mock<IDatabase>();
            database.Setup(x => x.ExecuteSqlCommandAsync(It.IsAny<string>(), It.IsAny<object[]>()))
                .ReturnsAsync(6);
            var entities = new Mock<IEntitiesContext>();
            entities.Setup(x => x.GetDatabase()).Returns(database.Object);
            var indexing = new Mock<IIndexingService>();
            var service = new PackageBatchUpdateService(entities.Object, indexing.Object);

            await service.UpdatePackagesAsync(packages, updateIndex);

            database.Verify(x => x.ExecuteSqlCommandAsync(
                It.Is<string>(query => query.Contains("WHERE [Key] IN (1, 2, 3)")),
                It.IsAny<object[]>()), Times.Once);
            indexing.Verify(x => x.UpdatePackage(packages[0]), updateIndex ? Times.Once() : Times.Never());
            indexing.Verify(x => x.UpdatePackage(packages[2]), updateIndex ? Times.Once() : Times.Never());
            indexing.Verify(x => x.UpdatePackage(packages[1]), Times.Never());
        }

        [Fact]
        public async Task DoesNotIndexWhenTheBulkUpdateAffectsAnUnexpectedNumberOfRows()
        {
            var database = new Mock<IDatabase>();
            database.Setup(x => x.ExecuteSqlCommandAsync(It.IsAny<string>(), It.IsAny<object[]>()))
                .ReturnsAsync(0);
            var entities = new Mock<IEntitiesContext>();
            entities.Setup(x => x.GetDatabase()).Returns(database.Object);
            var indexing = new Mock<IIndexingService>();
            var service = new PackageBatchUpdateService(entities.Object, indexing.Object);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.UpdatePackagesAsync(new[] { new Package { Key = 1 } }));

            indexing.Verify(x => x.UpdatePackage(It.IsAny<Package>()), Times.Never());
        }
    }
}
