// Copyright(c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Web;
using System.Web.Mvc;
using System.Web.Routing;
using Moq;
using Newtonsoft.Json;
using NuGet.Services.Entities;
using NuGet.Services.Validation;
using NuGetGallery.Areas.Admin.Controllers;
using NuGetGallery.Areas.Admin.Filters;
using NuGetGallery.Areas.Admin.Models;
using NuGetGallery.Areas.Admin.Services;
using NuGetGallery.Auditing;
using NuGetGallery.Configuration;
using NuGetGallery.Framework;
using Xunit;

namespace NuGetGallery.Areas.Admin.Controllers
{
    public class AdminApiControllerFacts
    {
        private static AdminApiController CreateController(
            string callerAzp = null,
            Mock<IPackageService> packageService = null,
            Mock<IReflowPackageService> reflowPackageService = null,
            Mock<ILockPackageService> lockPackageService = null,
            Mock<ILockUserService> lockUserService = null,
            Mock<IPackageDeleteService> packageDeleteService = null,
            Mock<IFeatureFlagService> featureFlagService = null,
            Mock<IUpdateListedService> updateListedService = null,
            ValidationAdminService validationAdminService = null,
            Mock<IValidationService> validationService = null,
            Mock<IUndoSoftDeleteBatchService> undoSoftDeleteBatchService = null,
            Mock<IAppConfiguration> appConfiguration = null)
        {
            packageService ??= new Mock<IPackageService>();
            reflowPackageService ??= new Mock<IReflowPackageService>();
            lockPackageService ??= new Mock<ILockPackageService>();
            lockUserService ??= new Mock<ILockUserService>();
            packageDeleteService ??= new Mock<IPackageDeleteService>();
            featureFlagService ??= new Mock<IFeatureFlagService>();
            updateListedService ??= new Mock<IUpdateListedService>();
            validationAdminService ??= CreateValidationAdminService();
            validationService ??= new Mock<IValidationService>();
            undoSoftDeleteBatchService ??= new Mock<IUndoSoftDeleteBatchService>();

            var controller = new AdminApiController(
                packageService.Object,
                reflowPackageService.Object,
                lockPackageService.Object,
                lockUserService.Object,
                packageDeleteService.Object,
                featureFlagService.Object,
                updateListedService.Object,
                undoSoftDeleteBatchService.Object,
                validationAdminService,
                validationService.Object,
                appConfiguration?.Object);

            var mockResponse = new Mock<HttpResponseBase>();
            mockResponse.SetupProperty(r => r.StatusCode);
            mockResponse.SetupProperty(r => r.TrySkipIisCustomErrors);

            var items = new Dictionary<object, object>
            {
                { "owin.Environment", new Dictionary<string, object>() }
            };

            if (callerAzp != null)
            {
                items[AdminApiAuthAttribute.CallerIdentityItemKey] = callerAzp;
            }

            var mockHttpContext = new Mock<HttpContextBase>();
            mockHttpContext.Setup(c => c.Response).Returns(mockResponse.Object);
            mockHttpContext.SetupGet(c => c.Items).Returns(items);

            var controllerContext = new ControllerContext
            {
                HttpContext = mockHttpContext.Object,
                RouteData = new RouteData(),
                Controller = controller
            };

            controller.ControllerContext = controllerContext;

            return controller;
        }

        private static T GetResponseData<T>(JsonResult result)
        {
            var json = JsonConvert.SerializeObject(result.Data);
            return JsonConvert.DeserializeObject<T>(json);
        }

        private static void SetupPackages(Mock<IPackageService> packageServiceMock, List<Package> packages)
        {
            foreach (var package in packages)
            {
                packageServiceMock
                    .Setup(s => s.FindPackageByIdAndVersionStrict(package.Id, package.Version))
                    .Returns(package);
            }
        }

        private static void ValidateModel(Controller controller, object model)
        {
            var validationContext = new ValidationContext(model, null, null);
            var validationResults = new List<ValidationResult>();

            Validator.TryValidateObject(model, validationContext, validationResults, validateAllProperties: true);

            foreach (var validationResult in validationResults)
            {
                foreach (var memberName in validationResult.MemberNames)
                {
                    controller.ModelState.AddModelError(memberName, validationResult.ErrorMessage);
                }
            }
        }

        private static void ValidateModelItems<T>(Controller controller, IEnumerable<T> items)
        {
            if (items == null)
            {
                return;
            }

            foreach (var item in items)
            {
                ValidateModel(controller, item);
            }
        }

        private static ValidationAdminService CreateValidationAdminService(
            Mock<IEntityRepository<PackageValidationSet>> validationSets = null,
            Mock<IEntityRepository<Package>> packages = null,
            Mock<IEntityRepository<SymbolPackage>> symbolPackages = null,
            Mock<IEntityRepository<ScanOperationState>> scanOperationStates = null)
        {
            if (validationSets == null)
            {
                validationSets = new Mock<IEntityRepository<PackageValidationSet>>();
                validationSets
                    .Setup(x => x.GetAll())
                    .Returns(() => Enumerable.Empty<PackageValidationSet>().AsQueryable());
            }

            if (packages == null)
            {
                packages = new Mock<IEntityRepository<Package>>();
                packages
                    .Setup(x => x.GetAll())
                    .Returns(() => Enumerable.Empty<Package>().AsQueryable());
            }

            if (symbolPackages == null)
            {
                symbolPackages = new Mock<IEntityRepository<SymbolPackage>>();
                symbolPackages
                    .Setup(x => x.GetAll())
                    .Returns(() => Enumerable.Empty<SymbolPackage>().AsQueryable());
            }

            if (scanOperationStates == null)
            {
                scanOperationStates = new Mock<IEntityRepository<ScanOperationState>>();
                scanOperationStates
                    .Setup(x => x.GetAll())
                    .Returns(() => Enumerable.Empty<ScanOperationState>().AsQueryable());
            }

            return new ValidationAdminService(
                validationSets.Object,
                new Mock<IEntityRepository<PackageValidation>>().Object,
                packages.Object,
                symbolPackages.Object,
                scanOperationStates.Object,
                new Mock<IValidationService>().Object,
                new Mock<IAuditingService>().Object);
        }

        public class TheReflowMethod : TestContainer
        {
            private readonly Mock<IReflowPackageService> _reflowPackageServiceMock;

            private readonly Package _availablePackage;
            private readonly Package _availablePackage2;
            private readonly Package _deletedPackage;

            public TheReflowMethod()
            {
                _reflowPackageServiceMock = new Mock<IReflowPackageService>();

                _availablePackage = new Package
                {
                    PackageRegistration = new PackageRegistration { Id = "Available.Package" },
                    Version = "1.0.0",
                    PackageStatusKey = PackageStatus.Available
                };

                _availablePackage2 = new Package
                {
                    PackageRegistration = new PackageRegistration { Id = "Available.Package.2" },
                    Version = "3.0.0-beta.1",
                    PackageStatusKey = PackageStatus.Available
                };

                _deletedPackage = new Package
                {
                    PackageRegistration = new PackageRegistration { Id = "Deleted.Package" },
                    Version = "1.0.0",
                    PackageStatusKey = PackageStatus.Deleted
                };

                // ReflowAsync returns the package for available packages, null for deleted
                _reflowPackageServiceMock
                    .Setup(s => s.ReflowAsync(_availablePackage.Id, _availablePackage.Version, It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync(_availablePackage);

                _reflowPackageServiceMock
                    .Setup(s => s.ReflowAsync(_availablePackage2.Id, _availablePackage2.Version, It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync(_availablePackage2);

                // Deleted package returns null from the service (not found internally)
                _reflowPackageServiceMock
                    .Setup(s => s.ReflowAsync(_deletedPackage.Id, _deletedPackage.Version, It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync((Package)null);
            }

            [Fact]
            public async Task Returns400WhenModelStateIsInvalidAsync()
            {
                var controller = CreateController();
                controller.ModelState.AddModelError("Packages", "The packages field is required.");

                var result = await controller.ReflowPackageAsync(new AdminReflowPackageRequest()) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenPackagesIsNullAsync()
            {
                var request = new AdminReflowPackageRequest { Packages = null, Reason = "test" };
                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.ReflowPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenPackagesIsEmptyAsync()
            {
                var request = new AdminReflowPackageRequest { Packages = [], Reason = "test" };
                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.ReflowPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenPackagesExceeds100Async()
            {
                var packages = new List<AdminReflowPackageIdentity>();
                for (int i = 0; i < 101; i++)
                {
                    packages.Add(new AdminReflowPackageIdentity { Id = $"Pkg{i}", Version = "1.0.0" });
                }

                var request = new AdminReflowPackageRequest { Packages = packages, Reason = "test" };
                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.ReflowPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenReasonIsMissingAsync()
            {
                var request = new AdminReflowPackageRequest
                {
                    Packages =
                    [
                        new AdminReflowPackageIdentity { Id = "A", Version = "1.0.0" }
                    ]
                };

                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.ReflowPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenVersionIsInvalidAsync()
            {
                var request = new AdminReflowPackageRequest
                {
                    Packages =
                    [
                        new AdminReflowPackageIdentity { Id = "A", Version = "not-a-version" }
                    ],
                    Reason = "test"
                };

                var controller = CreateController();
                ValidateModel(controller, request);
                ValidateModelItems(controller, request.Packages);

                var result = await controller.ReflowPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenAllPackagesNotFoundAsync()
            {
                var request = new AdminReflowPackageRequest
                {
                    Packages =
                    [
                        new AdminReflowPackageIdentity { Id = "DoesNotExist", Version = "1.0.0" }
                    ],
                    Reason = "test"
                };

                var controller = CreateController(reflowPackageService: _reflowPackageServiceMock);

                var result = await controller.ReflowPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);

                var response = GetResponseData<AdminReflowPackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminReflowPackageStatus.NotFound, response.Results[0].Status);
            }

            [Fact]
            public async Task Returns202WithAcceptedPackagesAsync()
            {
                var request = new AdminReflowPackageRequest
                {
                    Packages =
                    [
                        new AdminReflowPackageIdentity { Id = _availablePackage.Id, Version = _availablePackage.Version }
                    ],
                    Reason = "test reflow"
                };

                var controller = CreateController(
                    callerAzp: "test-app",
                    reflowPackageService: _reflowPackageServiceMock);

                var result = await controller.ReflowPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminReflowPackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminReflowPackageStatus.Accepted, response.Results[0].Status);

                _reflowPackageServiceMock.Verify(
                    s => s.ReflowAsync(_availablePackage.Id, _availablePackage.Version, "test reflow", "test-app"),
                    Times.Once);
            }

            [Fact]
            public async Task Returns202WithMixedStatusesAsync()
            {
                var request = new AdminReflowPackageRequest
                {
                    Packages =
                    [
                        new AdminReflowPackageIdentity { Id = _availablePackage.Id, Version = _availablePackage.Version },
                        new AdminReflowPackageIdentity { Id = "DoesNotExist", Version = "1.0.0" },
                        new AdminReflowPackageIdentity { Id = _availablePackage2.Id, Version = _availablePackage2.Version }
                    ],
                    Reason = "mixed test"
                };

                var controller = CreateController(reflowPackageService: _reflowPackageServiceMock);

                var result = await controller.ReflowPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminReflowPackageResponse>(result);
                Assert.Equal(3, response.Results.Count);
                Assert.Equal(AdminReflowPackageStatus.Accepted, response.Results[0].Status);
                Assert.Equal(AdminReflowPackageStatus.NotFound, response.Results[1].Status);
                Assert.Equal(AdminReflowPackageStatus.Accepted, response.Results[2].Status);
            }

            [Fact]
            public async Task DeduplicatesPackageIdentitiesAsync()
            {
                var request = new AdminReflowPackageRequest
                {
                    Packages =
                    [
                        new AdminReflowPackageIdentity { Id = _availablePackage.Id, Version = _availablePackage.Version },
                        new AdminReflowPackageIdentity { Id = _availablePackage.Id, Version = _availablePackage.Version },
                        new AdminReflowPackageIdentity { Id = _availablePackage2.Id, Version = _availablePackage2.Version }
                    ],
                    Reason = "dedupe test"
                };

                var controller = CreateController(
                    reflowPackageService: _reflowPackageServiceMock);

                var result = await controller.ReflowPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminReflowPackageResponse>(result);
                Assert.Equal(2, response.Results.Count);
                Assert.Equal(AdminReflowPackageStatus.Accepted, response.Results[0].Status);
                Assert.Equal(AdminReflowPackageStatus.Accepted, response.Results[1].Status);

                _reflowPackageServiceMock.Verify(
                    s => s.ReflowAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
                    Times.Exactly(2));
            }

            [Fact]
            public async Task ReturnsNotFoundForDeletedPackageAsync()
            {
                var request = new AdminReflowPackageRequest
                {
                    Packages =
                    [
                        new AdminReflowPackageIdentity { Id = _deletedPackage.Id, Version = _deletedPackage.Version }
                    ],
                    Reason = "deleted test"
                };

                var controller = CreateController(reflowPackageService: _reflowPackageServiceMock);

                var result = await controller.ReflowPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);

                var response = GetResponseData<AdminReflowPackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminReflowPackageStatus.NotFound, response.Results[0].Status);
            }

            [Fact]
            public async Task ReturnsFailedStatusWhenReflowThrowsAsync()
            {
                _reflowPackageServiceMock
                    .Setup(s => s.ReflowAsync(
                        _availablePackage.Id,
                        _availablePackage.Version,
                        It.IsAny<string>(),
                        It.IsAny<string>()))
                    .ThrowsAsync(new InvalidOperationException("reflow error"));

                var request = new AdminReflowPackageRequest
                {
                    Packages =
                    [
                        new AdminReflowPackageIdentity { Id = _availablePackage.Id, Version = _availablePackage.Version }
                    ],
                    Reason = "test"
                };

                var controller = CreateController(
                    reflowPackageService: _reflowPackageServiceMock);

                var result = await controller.ReflowPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);

                var response = GetResponseData<AdminReflowPackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminReflowPackageStatus.Failed, response.Results[0].Status);
            }
        }

        public class TheLockPackageMethod: TestContainer
        {
            [Fact]
            public async Task Returns400WhenModelStateIsInvalidAsync()
            {
                var controller = CreateController();
                controller.ModelState.AddModelError("Packages", "The packages field is required.");

                var result = await controller.LockPackageAsync(new AdminLockPackageRequest()) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenPackagesIsNullAsync()
            {
                var request = new AdminLockPackageRequest { Packages = null, Locked = true, Reason = "test" };
                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.LockPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenPackagesIsEmptyAsync()
            {
                var request = new AdminLockPackageRequest { Packages = [], Locked = true, Reason = "test" };
                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.LockPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenPackageEntryIsNullAsync()
            {
                var request = new AdminLockPackageRequest
                {
                    Packages = [null],
                    Locked = true,
                    Reason = "test"
                };

                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.LockPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenPackagesExceeds100Async()
            {
                var packages = new List<AdminLockPackageIdentity>();
                for (int i = 0; i < 101; i++)
                {
                    packages.Add(new AdminLockPackageIdentity { Id = $"Pkg{i}" });
                }

                var request = new AdminLockPackageRequest { Packages = packages, Locked = true, Reason = "test" };
                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.LockPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenLockedIsMissingAsync()
            {
                var request = new AdminLockPackageRequest
                {
                    Packages = [new AdminLockPackageIdentity { Id = "My.Package" }],
                    Reason = "test"
                };

                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.LockPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenReasonIsMissingAsync()
            {
                var request = new AdminLockPackageRequest
                {
                    Packages = [new AdminLockPackageIdentity { Id = "My.Package" }],
                    Locked = true
                };

                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.LockPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns202WithAcceptedPackagesAsync()
            {
                var lockPackageService = new Mock<ILockPackageService>();
                lockPackageService
                    .Setup(s => s.SetLockStateAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync(LockPackageServiceResult.Success);

                var request = new AdminLockPackageRequest
                {
                    Packages = [new AdminLockPackageIdentity { Id = "My.Package" }],
                    Locked = true,
                    Reason = "test lock"
                };

                var controller = CreateController(
                    callerAzp: "test-app",
                    lockPackageService: lockPackageService);

                var result = await controller.LockPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminLockPackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminLockPackageStatus.Accepted, response.Results[0].Status);

                lockPackageService.Verify(
                    s => s.SetLockStateAsync("My.Package", true, "test lock", "test-app"),
                    Times.Once);
            }

            [Fact]
            public async Task DeduplicatesPackageIdsCaseInsensitiveAsync()
            {
                var lockPackageService = new Mock<ILockPackageService>();
                lockPackageService
                    .Setup(s => s.SetLockStateAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync(LockPackageServiceResult.Success);

                var request = new AdminLockPackageRequest
                {
                    Packages =
                    [
                        new AdminLockPackageIdentity { Id = "My.Package" },
                        new AdminLockPackageIdentity { Id = "my.package" },
                        new AdminLockPackageIdentity { Id = "Other.Package" }
                    ],
                    Locked = true,
                    Reason = "dedupe test"
                };

                var controller = CreateController(lockPackageService: lockPackageService);

                var result = await controller.LockPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminLockPackageResponse>(result);
                Assert.Equal(2, response.Results.Count);

                lockPackageService.Verify(
                    s => s.SetLockStateAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()),
                    Times.Exactly(2));
            }

            [Theory]
            [InlineData(true)]
            [InlineData(false)]
            public async Task PassesLockedFieldToServiceAsync(bool locked)
            {
                var lockPackageService = new Mock<ILockPackageService>();
                lockPackageService
                    .Setup(s => s.SetLockStateAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync(LockPackageServiceResult.Success);

                var request = new AdminLockPackageRequest
                {
                    Packages = [new AdminLockPackageIdentity { Id = "My.Package" }],
                    Locked = locked,
                    Reason = "toggle test"
                };

                var controller = CreateController(lockPackageService: lockPackageService);

                await controller.LockPackageAsync(request);

                lockPackageService.Verify(
                    s => s.SetLockStateAsync("My.Package", locked, "toggle test", It.IsAny<string>()),
                    Times.Once);
            }

            [Fact]
            public async Task PassesReasonAndCallerAzpAsync()
            {
                var lockPackageService = new Mock<ILockPackageService>();
                lockPackageService
                    .Setup(s => s.SetLockStateAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync(LockPackageServiceResult.Success);

                var request = new AdminLockPackageRequest
                {
                    Packages = [new AdminLockPackageIdentity { Id = "My.Package" }],
                    Locked = true,
                    Reason = "security incident"
                };

                var controller = CreateController(
                    callerAzp: "my-service-principal",
                    lockPackageService: lockPackageService);

                await controller.LockPackageAsync(request);

                lockPackageService.Verify(
                    s => s.SetLockStateAsync("My.Package", true, "security incident", "my-service-principal"),
                    Times.Once);
            }

            [Fact]
            public async Task ReturnsNotFoundWhenPackageDoesNotExistAsync()
            {
                var lockPackageService = new Mock<ILockPackageService>();
                lockPackageService
                    .Setup(s => s.SetLockStateAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync(LockPackageServiceResult.PackageNotFound);

                var request = new AdminLockPackageRequest
                {
                    Packages = [new AdminLockPackageIdentity { Id = "DoesNotExist" }],
                    Locked = true,
                    Reason = "test"
                };

                var controller = CreateController(lockPackageService: lockPackageService);

                var result = await controller.LockPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);

                var response = GetResponseData<AdminLockPackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminLockPackageStatus.NotFound, response.Results[0].Status);
            }
        }

        public class TheLockUserMethod : TestContainer
        {
            [Fact]
            public async Task Returns400WhenModelStateIsInvalidAsync()
            {
                var controller = CreateController();
                controller.ModelState.AddModelError("Users", "The users field is required.");

                var result = await controller.LockUserAsync(new AdminLockUserRequest()) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenUsersIsNullAsync()
            {
                var request = new AdminLockUserRequest { Users = null, Locked = true, Reason = "test" };
                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.LockUserAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenUsersIsEmptyAsync()
            {
                var request = new AdminLockUserRequest { Users = [], Locked = true, Reason = "test" };
                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.LockUserAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenUsersExceeds10Async()
            {
                var users = new List<AdminUserIdentity>();
                for (int i = 0; i < 11; i++)
                {
                    users.Add(new AdminUserIdentity { Username = $"user{i}" });
                }

                var request = new AdminLockUserRequest { Users = users, Locked = true, Reason = "test" };
                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.LockUserAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenUserEntryIsNullAsync()
            {
                var request = new AdminLockUserRequest
                {
                    Users = [null],
                    Locked = true,
                    Reason = "test"
                };

                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.LockUserAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenUsernameIsNullAsync()
            {
                var request = new AdminLockUserRequest
                {
                    Users = [new AdminUserIdentity { Username = null }],
                    Locked = true,
                    Reason = "test"
                };

                var controller = CreateController();
                ValidateModel(controller, request);
                ValidateModelItems(controller, request.Users);

                var result = await controller.LockUserAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenLockedIsMissingAsync()
            {
                var request = new AdminLockUserRequest
                {
                    Users = [new AdminUserIdentity { Username = "testuser" }],
                    Reason = "test"
                };

                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.LockUserAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenReasonIsMissingAsync()
            {
                var request = new AdminLockUserRequest
                {
                    Users = [new AdminUserIdentity { Username = "testuser" }],
                    Locked = true
                };

                var controller = CreateController();
                ValidateModel(controller, request);

                var result = await controller.LockUserAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns202WithAcceptedUsersAsync()
            {
                var lockUserService = new Mock<ILockUserService>();
                lockUserService
                    .Setup(s => s.SetLockStateAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync(LockUserServiceResult.Success);

                var request = new AdminLockUserRequest
                {
                    Users = [new AdminUserIdentity { Username = "badactor42" }],
                    Locked = true,
                    Reason = "TOS violation"
                };

                var controller = CreateController(
                    callerAzp: "test-app",
                    lockUserService: lockUserService);

                var result = await controller.LockUserAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminLockUserResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminLockUserStatus.Accepted, response.Results[0].Status);

                lockUserService.Verify(
                    s => s.SetLockStateAsync("badactor42", true, "TOS violation", "test-app"),
                    Times.Once);
            }

            [Fact]
            public async Task DeduplicatesUsernamesCaseInsensitiveAsync()
            {
                var lockUserService = new Mock<ILockUserService>();
                lockUserService
                    .Setup(s => s.SetLockStateAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync(LockUserServiceResult.Success);

                var request = new AdminLockUserRequest
                {
                    Users =
                    [
                        new AdminUserIdentity { Username = "Alice" },
                        new AdminUserIdentity { Username = "alice" },
                        new AdminUserIdentity { Username = "Bob" }
                    ],
                    Locked = true,
                    Reason = "dedupe test"
                };

                var controller = CreateController(lockUserService: lockUserService);

                var result = await controller.LockUserAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminLockUserResponse>(result);
                Assert.Equal(2, response.Results.Count);

                lockUserService.Verify(
                    s => s.SetLockStateAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()),
                    Times.Exactly(2));
            }

            [Theory]
            [InlineData(true)]
            [InlineData(false)]
            public async Task PassesLockedFieldToServiceAsync(bool locked)
            {
                var lockUserService = new Mock<ILockUserService>();
                lockUserService
                    .Setup(s => s.SetLockStateAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync(LockUserServiceResult.Success);

                var request = new AdminLockUserRequest
                {
                    Users = [new AdminUserIdentity { Username = "testuser" }],
                    Locked = locked,
                    Reason = "toggle test"
                };

                var controller = CreateController(lockUserService: lockUserService);

                await controller.LockUserAsync(request);

                lockUserService.Verify(
                    s => s.SetLockStateAsync("testuser", locked, "toggle test", It.IsAny<string>()),
                    Times.Once);
            }

            [Fact]
            public async Task PassesReasonAndCallerAzpAsync()
            {
                var lockUserService = new Mock<ILockUserService>();
                lockUserService
                    .Setup(s => s.SetLockStateAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync(LockUserServiceResult.Success);

                var request = new AdminLockUserRequest
                {
                    Users = [new AdminUserIdentity { Username = "testuser" }],
                    Locked = true,
                    Reason = "TOS violation"
                };

                var controller = CreateController(
                    callerAzp: "my-service-principal",
                    lockUserService: lockUserService);

                await controller.LockUserAsync(request);

                lockUserService.Verify(
                    s => s.SetLockStateAsync("testuser", true, "TOS violation", "my-service-principal"),
                    Times.Once);
            }

            [Fact]
            public async Task ReturnsNotFoundWhenUserDoesNotExistAsync()
            {
                var lockUserService = new Mock<ILockUserService>();
                lockUserService
                    .Setup(s => s.SetLockStateAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<string>()))
                    .ReturnsAsync(LockUserServiceResult.UserNotFound);

                var request = new AdminLockUserRequest
                {
                    Users = [new AdminUserIdentity { Username = "nonexistentuser" }],
                    Locked = true,
                    Reason = "test"
                };

                var controller = CreateController(lockUserService: lockUserService);

                var result = await controller.LockUserAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);

                var response = GetResponseData<AdminLockUserResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminLockUserStatus.NotFound, response.Results[0].Status);
            }
        }

        public class TheSoftDeletePackageMethod : TestContainer
        {
            private readonly Mock<IPackageService> _packageServiceMock;
            private readonly Mock<IPackageDeleteService> _packageDeleteServiceMock;
            private readonly Mock<IFeatureFlagService> _featureFlagServiceMock;

            private readonly Package _availablePackage;
            private readonly Package _availablePackage2;
            private readonly Package _deletedPackage;

            public TheSoftDeletePackageMethod()
            {
                _packageServiceMock = new Mock<IPackageService>();
                _packageDeleteServiceMock = new Mock<IPackageDeleteService>();
                _featureFlagServiceMock = new Mock<IFeatureFlagService>();
                _featureFlagServiceMock.Setup(f => f.IsAdminApiSoftDeleteEnabled()).Returns(true);

                _availablePackage = new Package
                {
                    PackageRegistration = new PackageRegistration { Id = "Available.Package" },
                    Version = "1.0.0",
                    PackageStatusKey = PackageStatus.Available
                };

                _availablePackage2 = new Package
                {
                    PackageRegistration = new PackageRegistration { Id = "Available.Package.2" },
                    Version = "3.0.0-beta.1",
                    PackageStatusKey = PackageStatus.Available
                };

                _deletedPackage = new Package
                {
                    PackageRegistration = new PackageRegistration { Id = "Deleted.Package" },
                    Version = "1.0.0",
                    PackageStatusKey = PackageStatus.Deleted
                };

                SetupPackages(_packageServiceMock, [_availablePackage, _availablePackage2, _deletedPackage]);
            }

            private AdminApiController CreateSoftDeleteController(
                string callerAzp = null,
                Mock<IPackageService> packageService = null,
                Mock<IPackageDeleteService> packageDeleteService = null)
            {
                return CreateController(
                    callerAzp: callerAzp,
                    packageService: packageService,
                    packageDeleteService: packageDeleteService,
                    featureFlagService: _featureFlagServiceMock);
            }

            [Fact]
            public async Task Returns400WhenModelStateIsInvalidAsync()
            {
                var controller = CreateSoftDeleteController();
                controller.ModelState.AddModelError("Packages", "The packages field is required.");

                var result = await controller.SoftDeletePackageAsync(new AdminSoftDeletePackageRequest()) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenPackagesIsNullAsync()
            {
                var request = new AdminSoftDeletePackageRequest { Packages = null, Reason = "test" };
                var controller = CreateSoftDeleteController();
                ValidateModel(controller, request);

                var result = await controller.SoftDeletePackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenPackagesIsEmptyAsync()
            {
                var request = new AdminSoftDeletePackageRequest { Packages = [], Reason = "test" };
                var controller = CreateSoftDeleteController();
                ValidateModel(controller, request);

                var result = await controller.SoftDeletePackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenPackageEntryIsNullAsync()
            {
                var request = new AdminSoftDeletePackageRequest
                {
                    Packages = [null],
                    Reason = "test"
                };

                var controller = CreateSoftDeleteController();
                ValidateModel(controller, request);

                var result = await controller.SoftDeletePackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenPackagesExceeds100Async()
            {
                var packages = new List<AdminSoftDeletePackageIdentity>();
                for (int i = 0; i < 101; i++)
                {
                    packages.Add(new AdminSoftDeletePackageIdentity { Id = $"Pkg{i}", Version = "1.0.0" });
                }

                var request = new AdminSoftDeletePackageRequest { Packages = packages, Reason = "test" };
                var controller = CreateSoftDeleteController();
                ValidateModel(controller, request);

                var result = await controller.SoftDeletePackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenReasonIsMissingAsync()
            {
                var request = new AdminSoftDeletePackageRequest
                {
                    Packages =
                    [
                        new AdminSoftDeletePackageIdentity { Id = "A", Version = "1.0.0" }
                    ]
                };

                var controller = CreateSoftDeleteController();
                ValidateModel(controller, request);

                var result = await controller.SoftDeletePackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenVersionIsInvalidAsync()
            {
                var request = new AdminSoftDeletePackageRequest
                {
                    Packages =
                    [
                        new AdminSoftDeletePackageIdentity { Id = "A", Version = "not-a-version" }
                    ],
                    Reason = "test"
                };

                var controller = CreateSoftDeleteController();
                ValidateModel(controller, request);
                ValidateModelItems(controller, request.Packages);

                var result = await controller.SoftDeletePackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenAllPackagesNotFoundAsync()
            {
                var request = new AdminSoftDeletePackageRequest
                {
                    Packages =
                    [
                        new AdminSoftDeletePackageIdentity { Id = "DoesNotExist", Version = "1.0.0" }
                    ],
                    Reason = "test"
                };

                var controller = CreateSoftDeleteController(packageService: _packageServiceMock);

                var result = await controller.SoftDeletePackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);

                var response = GetResponseData<AdminSoftDeletePackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminSoftDeletePackageStatus.NotFound, response.Results[0].Status);
            }

            [Theory]
            [InlineData(null)]
            [InlineData("false")]
            public async Task Returns202WithAcceptedPackagesAsync(string undoDelete)
            {
                var request = new AdminSoftDeletePackageRequest
                {
                    Packages =
                    [
                        new AdminSoftDeletePackageIdentity { Id = _availablePackage.Id, Version = _availablePackage.Version }
                    ],
                    Reason = "malware"
                };

                var controller = CreateSoftDeleteController(
                    callerAzp: "test-app",
                    packageService: _packageServiceMock,
                    packageDeleteService: _packageDeleteServiceMock);

                if (undoDelete != null)
                {
                    request.UndoDelete = bool.Parse(undoDelete);
                }

                var result = await controller.SoftDeletePackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminSoftDeletePackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminSoftDeletePackageStatus.Accepted, response.Results[0].Status);

                _packageDeleteServiceMock.Verify(
                    s => s.SoftDeletePackagesAsync(
                        It.Is<IEnumerable<Package>>(p => new List<Package>(p).Count == 1),
                        null,
                        "malware",
                        "test-app",
                        true),
                    Times.Once);
            }

            [Fact]
            public async Task Returns202WithMixedStatusesAsync()
            {
                var request = new AdminSoftDeletePackageRequest
                {
                    Packages =
                    [
                        new AdminSoftDeletePackageIdentity { Id = _availablePackage.Id, Version = _availablePackage.Version },
                        new AdminSoftDeletePackageIdentity { Id = "DoesNotExist", Version = "1.0.0" },
                        new AdminSoftDeletePackageIdentity { Id = _availablePackage2.Id, Version = _availablePackage2.Version }
                    ],
                    Reason = "mixed test"
                };

                var controller = CreateSoftDeleteController(
                    packageService: _packageServiceMock,
                    packageDeleteService: _packageDeleteServiceMock);

                var result = await controller.SoftDeletePackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminSoftDeletePackageResponse>(result);
                Assert.Equal(3, response.Results.Count);
                Assert.Equal(AdminSoftDeletePackageStatus.Accepted, response.Results[0].Status);
                Assert.Equal(AdminSoftDeletePackageStatus.NotFound, response.Results[1].Status);
                Assert.Equal(AdminSoftDeletePackageStatus.Accepted, response.Results[2].Status);
            }

            [Fact]
            public async Task DeduplicatesPackageIdentitiesAsync()
            {
                var request = new AdminSoftDeletePackageRequest
                {
                    Packages =
                    [
                        new AdminSoftDeletePackageIdentity { Id = _availablePackage.Id, Version = _availablePackage.Version },
                        new AdminSoftDeletePackageIdentity { Id = _availablePackage.Id, Version = _availablePackage.Version },
                        new AdminSoftDeletePackageIdentity { Id = _availablePackage2.Id, Version = _availablePackage2.Version }
                    ],
                    Reason = "dedupe test"
                };

                var controller = CreateSoftDeleteController(
                    packageService: _packageServiceMock,
                    packageDeleteService: _packageDeleteServiceMock);

                var result = await controller.SoftDeletePackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminSoftDeletePackageResponse>(result);
                Assert.Equal(2, response.Results.Count);
                Assert.All(response.Results, r => Assert.Equal(AdminSoftDeletePackageStatus.Accepted, r.Status));
            }

            [Fact]
            public async Task ReturnsNotFoundForDeletedPackageAsync()
            {
                var request = new AdminSoftDeletePackageRequest
                {
                    Packages =
                    [
                        new AdminSoftDeletePackageIdentity { Id = _deletedPackage.Id, Version = _deletedPackage.Version }
                    ],
                    Reason = "deleted test"
                };

                var controller = CreateSoftDeleteController(packageService: _packageServiceMock);

                var result = await controller.SoftDeletePackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);

                var response = GetResponseData<AdminSoftDeletePackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminSoftDeletePackageStatus.NotFound, response.Results[0].Status);
            }

        }

        public class TheUndoSoftDeletePackageMethod
        {
            private readonly Mock<IUndoSoftDeleteBatchService> _undo = new Mock<IUndoSoftDeleteBatchService>(MockBehavior.Strict);
            private readonly Mock<IPackageDeleteService> _delete = new Mock<IPackageDeleteService>(MockBehavior.Strict);
            private readonly Mock<IPackageService> _packages = new Mock<IPackageService>(MockBehavior.Strict);
            private readonly Mock<IFeatureFlagService> _flags = new Mock<IFeatureFlagService>();

            private AdminApiController CreateUndoController()
            {
                _flags.Setup(service => service.IsAdminApiSoftDeleteEnabled()).Returns(true);
                return CreateController(
                    callerAzp: "test-app",
                    packageService: _packages,
                    packageDeleteService: _delete,
                    featureFlagService: _flags,
                    undoSoftDeleteBatchService: _undo);
            }

            private static AdminSoftDeletePackageRequest CreateRequest()
            {
                return new AdminSoftDeletePackageRequest
                {
                    Packages = [new AdminSoftDeletePackageIdentity { Id = " Example.Package ", Version = " 1.0 " }],
                    Reason = "Restore accidental deletion",
                    UndoDelete = true
                };
            }

            [Theory]
            [InlineData(null, false)]
            [InlineData("false", false)]
            [InlineData("true", true)]
            public void BindsOptionalUndoDelete(string value, bool expected)
            {
                var controller = CreateUndoController();
                var request = BindRequest(controller, value);

                Assert.True(controller.ModelState.IsValid);
                Assert.Equal(expected, request.UndoDelete);
            }

            [Fact]
            public async Task RejectsInvalidBooleanWithoutDeleting()
            {
                var controller = CreateUndoController();
                var request = BindRequest(controller, "invalid");

                Assert.False(controller.ModelState.IsValid);
                Assert.NotNull(await controller.SoftDeletePackageAsync(request));
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
                _undo.VerifyNoOtherCalls();
                _delete.VerifyNoOtherCalls();
            }

            private static AdminSoftDeletePackageRequest BindRequest(AdminApiController controller, string undoDelete)
            {
                var values = new NameValueCollection
                {
                    { "Packages[0].Id", "Example.Package" },
                    { "Packages[0].Version", "1.0.0" },
                    { "Reason", "Restore accidental deletion" }
                };
                if (undoDelete != null)
                {
                    values.Add("UndoDelete", undoDelete);
                }

                var context = new ModelBindingContext
                {
                    ModelMetadata = ModelMetadataProviders.Current.GetMetadataForType(null, typeof(AdminSoftDeletePackageRequest)),
                    ModelState = controller.ModelState,
                    ValueProvider = new NameValueCollectionValueProvider(values, CultureInfo.InvariantCulture)
                };
                return (AdminSoftDeletePackageRequest)new DefaultModelBinder().BindModel(controller.ControllerContext, context);
            }

            [Theory]
            [InlineData(true, true, HttpStatusCode.Accepted)]
            [InlineData(true, false, HttpStatusCode.Accepted)]
            [InlineData(false, false, HttpStatusCode.BadRequest)]
            public async Task ReturnsIndependentUndoResults(bool firstSucceeds, bool secondSucceeds, HttpStatusCode expectedStatus)
            {
                var controller = CreateUndoController();
                var request = CreateRequest();
                request.Packages.Add(new AdminSoftDeletePackageIdentity { Id = "Other.Package", Version = "2.0" });
                _undo.Setup(service => service.UndoAsync(It.IsAny<IReadOnlyList<UndoPackageRequest>>(), request.Reason, "test-app"))
                    .ReturnsAsync((IReadOnlyList<UndoPackageRequest> packages, string reason, string caller) =>
                        new UndoSoftDeleteBatchResult([
                            new UndoSoftDeletePackageResult(packages[0], firstSucceeds ? null : new UserSafeException("Recovery data is missing.")),
                            new UndoSoftDeletePackageResult(packages[1], secondSucceeds ? null : new InvalidOperationException("Internal details"))
                        ]));

                var result = Assert.IsType<JsonResult>(await controller.SoftDeletePackageAsync(request));

                Assert.Equal((int)expectedStatus, controller.Response.StatusCode);
                var response = GetResponseData<AdminSoftDeletePackageResponse>(result);
                Assert.Equal(2, response.Results.Count);
                Assert.Equal("Example.Package", response.Results[0].Id);
                Assert.Equal("1.0.0", response.Results[0].Version);
                Assert.Equal(firstSucceeds ? AdminSoftDeletePackageStatus.Accepted : AdminSoftDeletePackageStatus.Failed, response.Results[0].Status);
                Assert.Equal(secondSucceeds ? AdminSoftDeletePackageStatus.Accepted : AdminSoftDeletePackageStatus.Failed, response.Results[1].Status);
                Assert.DoesNotContain("Internal details", JsonConvert.SerializeObject(result.Data));
                _undo.Verify(service => service.UndoAsync(It.IsAny<IReadOnlyList<UndoPackageRequest>>(), request.Reason, "test-app"), Times.Once);
                _delete.VerifyNoOtherCalls();
                _packages.VerifyNoOtherCalls();
            }

            [Fact]
            public async Task DeduplicatesAndNormalizesBeforeUndo()
            {
                var controller = CreateUndoController();
                var request = CreateRequest();
                request.Packages.Add(new AdminSoftDeletePackageIdentity { Id = "example.package", Version = "1.0.0" });
                _undo.Setup(service => service.UndoAsync(
                    It.Is<IReadOnlyList<UndoPackageRequest>>(packages => packages.Count == 1
                        && packages[0].Id == "Example.Package" && packages[0].Version == "1.0.0"),
                    request.Reason, "test-app"))
                    .ReturnsAsync((IReadOnlyList<UndoPackageRequest> packages, string reason, string caller) =>
                        new UndoSoftDeleteBatchResult([new UndoSoftDeletePackageResult(packages[0])]));

                Assert.IsType<JsonResult>(await controller.SoftDeletePackageAsync(request));
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);
                _undo.VerifyAll();
            }

            [Fact]
            public async Task ReportsBatchExceptionWithoutFallingBackToDelete()
            {
                var controller = CreateUndoController();
                var request = CreateRequest();
                _undo.Setup(service => service.UndoAsync(It.IsAny<IReadOnlyList<UndoPackageRequest>>(), request.Reason, "test-app"))
                    .ThrowsAsync(new InvalidOperationException("Internal details"));

                var result = Assert.IsType<JsonResult>(await controller.SoftDeletePackageAsync(request));

                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
                Assert.Equal(AdminSoftDeletePackageStatus.Failed, Assert.Single(GetResponseData<AdminSoftDeletePackageResponse>(result).Results).Status);
                _delete.VerifyNoOtherCalls();
            }

            [Theory]
            [InlineData(false)]
            [InlineData(true)]
            public void AppliesUndoReasonLimitOnlyToUndo(bool undoDelete)
            {
                var controller = CreateUndoController();
                var request = CreateRequest();
                request.UndoDelete = undoDelete;
                request.Reason = new string('a', 1001);
                ValidateModel(controller, request);

                Assert.Equal(!undoDelete, controller.ModelState.IsValid);
            }

            [Fact]
            public async Task RespectsExistingFeatureGate()
            {
                var controller = CreateUndoController();
                _flags.Setup(service => service.IsAdminApiSoftDeleteEnabled()).Returns(false);

                var result = Assert.IsType<HttpStatusCodeResult>(await controller.SoftDeletePackageAsync(CreateRequest()));

                Assert.Equal((int)HttpStatusCode.NotFound, result.StatusCode);
                _undo.VerifyNoOtherCalls();
                _delete.VerifyNoOtherCalls();
            }
        }

        public class TheUpdateListedMethod : TestContainer
        {
            private readonly Mock<IUpdateListedService> _updateListedServiceMock;

            public TheUpdateListedMethod()
            {
                _updateListedServiceMock = new Mock<IUpdateListedService>();
            }

            [Fact]
            public async Task Returns400WhenModelStateIsInvalid()
            {
                var controller = CreateController(updateListedService: _updateListedServiceMock);
                controller.ModelState.AddModelError("Packages", "The packages field is required.");

                var result = await controller.UpdateListedPackageAsync(new AdminUpdateListedPackageRequest()) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenListedIsNull()
            {
                var controller = CreateController(updateListedService: _updateListedServiceMock);
                var request = new AdminUpdateListedPackageRequest
                {
                    Packages =
                    [
                        new AdminUpdateListedPackageIdentity { Id = "TestPackage", Version = "1.0.0" }
                    ],
                    Reason = "Test reason"
                };

                ValidateModel(controller, request);

                var result = await controller.UpdateListedPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenReasonIsMissing()
            {
                var controller = CreateController(updateListedService: _updateListedServiceMock);
                var request = new AdminUpdateListedPackageRequest
                {
                    Packages =
                    [
                        new AdminUpdateListedPackageIdentity { Id = "TestPackage", Version = "1.0.0" }
                    ],
                    Listed = false
                };

                ValidateModel(controller, request);

                var result = await controller.UpdateListedPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task Returns400WhenPackageVersionIsInvalid()
            {
                var controller = CreateController(updateListedService: _updateListedServiceMock);
                var request = new AdminUpdateListedPackageRequest
                {
                    Packages =
                    [
                        new AdminUpdateListedPackageIdentity { Id = "TestPackage", Version = "not-a-version" }
                    ],
                    Listed = false,
                    Reason = "Test reason"
                };

                ValidateModel(controller, request);
                ValidateModelItems(controller, request.Packages);

                var result = await controller.UpdateListedPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task ReturnsAcceptedWhenRequestIsValid()
            {
                _updateListedServiceMock
                    .Setup(s => s.UpdateListedAsync(
                        It.IsAny<IReadOnlyList<UpdateListedPackageIdentity>>(),
                        It.IsAny<bool>(),
                        It.IsAny<string>(),
                        It.IsAny<string>()))
                    .ReturnsAsync(
                    [
                        new UpdateListedPackageResult
                        {
                            Id = "TestPackage",
                            Version = "1.0.0",
                            Result = UpdateListedServiceResult.Success
                        }
                    ]);

                var controller = CreateController(updateListedService: _updateListedServiceMock);
                var request = new AdminUpdateListedPackageRequest
                {
                    Packages =
                    [
                        new AdminUpdateListedPackageIdentity { Id = "TestPackage", Version = "1.0.0" }
                    ],
                    Listed = false,
                    Reason = "Test reason"
                };

                var result = await controller.UpdateListedPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminUpdateListedPackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminUpdateListedPackageStatus.Accepted, response.Results[0].Status);
            }

            [Fact]
            public async Task DeduplicatesPackageEntries()
            {
                _updateListedServiceMock
                    .Setup(s => s.UpdateListedAsync(
                        It.IsAny<IReadOnlyList<UpdateListedPackageIdentity>>(),
                        It.IsAny<bool>(),
                        It.IsAny<string>(),
                        It.IsAny<string>()))
                    .ReturnsAsync(
                    [
                        new UpdateListedPackageResult
                        {
                            Id = "TestPackage",
                            Version = "1.0.0",
                            Result = UpdateListedServiceResult.Success
                        }
                    ]);

                var controller = CreateController(updateListedService: _updateListedServiceMock);
                var request = new AdminUpdateListedPackageRequest
                {
                    Packages =
                    [
                        new AdminUpdateListedPackageIdentity { Id = "TestPackage", Version = "1.0.0" },
                        new AdminUpdateListedPackageIdentity { Id = "TestPackage", Version = "1.0.0" }
                    ],
                    Listed = false,
                    Reason = "Test reason"
                };

                var result = await controller.UpdateListedPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                _updateListedServiceMock.Verify(
                    s => s.UpdateListedAsync(
                        It.Is<IReadOnlyList<UpdateListedPackageIdentity>>(p => p.Count == 1),
                        It.IsAny<bool>(),
                        It.IsAny<string>(),
                        It.IsAny<string>()),
                    Times.Once);
            }

            [Fact]
            public async Task Returns400WhenAllPackagesNotFound()
            {
                _updateListedServiceMock
                    .Setup(s => s.UpdateListedAsync(
                        It.IsAny<IReadOnlyList<UpdateListedPackageIdentity>>(),
                        It.IsAny<bool>(),
                        It.IsAny<string>(),
                        It.IsAny<string>()))
                    .ReturnsAsync(
                    [
                        new UpdateListedPackageResult
                        {
                            Id = "NonExistent",
                            Version = "1.0.0",
                            Result = UpdateListedServiceResult.PackageNotFound
                        }
                    ]);

                var controller = CreateController(updateListedService: _updateListedServiceMock);
                var request = new AdminUpdateListedPackageRequest
                {
                    Packages =
                    [
                        new AdminUpdateListedPackageIdentity { Id = "NonExistent", Version = "1.0.0" }
                    ],
                    Listed = false,
                    Reason = "Test reason"
                };

                var result = await controller.UpdateListedPackageAsync(request) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);

                var response = GetResponseData<AdminUpdateListedPackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminUpdateListedPackageStatus.NotFound, response.Results[0].Status);
            }

            [Fact]
            public async Task PassesReasonAndCallerIdentityToService()
            {
                _updateListedServiceMock
                    .Setup(s => s.UpdateListedAsync(
                        It.IsAny<IReadOnlyList<UpdateListedPackageIdentity>>(),
                        It.IsAny<bool>(),
                        It.IsAny<string>(),
                        It.IsAny<string>()))
                    .ReturnsAsync(
                    [
                        new UpdateListedPackageResult
                        {
                            Id = "TestPackage",
                            Version = "1.0.0",
                            Result = UpdateListedServiceResult.Success
                        }
                    ]);

                var controller = CreateController(
                    callerAzp: "test-client-id",
                    updateListedService: _updateListedServiceMock);
                var request = new AdminUpdateListedPackageRequest
                {
                    Packages =
                    [
                        new AdminUpdateListedPackageIdentity { Id = "TestPackage", Version = "1.0.0" }
                    ],
                    Listed = true,
                    Reason = "Relisting for production"
                };

                await controller.UpdateListedPackageAsync(request);

                _updateListedServiceMock.Verify(
                    s => s.UpdateListedAsync(
                        It.IsAny<IReadOnlyList<UpdateListedPackageIdentity>>(),
                        true,
                        "Relisting for production",
                        "test-client-id"),
                    Times.Once);
            }
        }

        public class TheGetPendingValidationsMethod
        {
            [Fact]
            public void ReturnsEmptyResultsWhenNoPendingValidations()
            {
                // Arrange
                var controller = CreateController();

                // Act
                var result = controller.GetPendingValidations() as JsonResult;

                // Assert
                Assert.NotNull(result);
                Assert.Equal(JsonRequestBehavior.AllowGet, result.JsonRequestBehavior);
                Assert.Equal((int)HttpStatusCode.OK, controller.Response.StatusCode);

                var response = GetResponseData<AdminPendingValidationsResponse>(result);
                Assert.NotNull(response.Results);
                Assert.Empty(response.Results);
            }

            [Fact]
            public void OverridesMaxJsonLength()
            {
                // Arrange
                var appConfiguration = new Mock<IAppConfiguration>();
                appConfiguration
                    .Setup(c => c.MaxJsonLengthOverride)
                    .Returns(12345);
                var controller = CreateController(appConfiguration: appConfiguration);

                // Act
                var result = controller.GetPendingValidations();

                // Assert
                var jsonResult = Assert.IsType<JsonResult>(result);
                Assert.Equal(12345, jsonResult.MaxJsonLength);
            }

            [Fact]
            public void ReturnsPopulatedResultsForPendingPackageValidations()
            {
                // Arrange
                var packages = new Mock<IEntityRepository<Package>>();
                packages
                    .Setup(x => x.GetAll())
                    .Returns(() => new[]
                    {
                        new Package { Key = 1, PackageStatusKey = PackageStatus.Validating },
                        new Package { Key = 2, PackageStatusKey = PackageStatus.Available },
                    }.AsQueryable());

                var validationSets = new Mock<IEntityRepository<PackageValidationSet>>();
                var validationSet = new PackageValidationSet
                {
                    Key = 100,
                    ValidationTrackingId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
                    PackageKey = 1,
                    PackageId = "TestPackage",
                    PackageNormalizedVersion = "1.0.0",
                    ValidatingType = ValidatingType.Package,
                    ValidationSetStatus = ValidationSetStatus.InProgress,
                    Created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    Updated = new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Utc),
                    PackageValidations = new List<PackageValidation>
                    {
                        new PackageValidation
                        {
                            Key = Guid.Parse("22222222-2222-2222-2222-222222222222"),
                            Type = "PackageSigning",
                            ValidationStatus = ValidationStatus.Incomplete,
                            Started = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                            ValidationStatusTimestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                        }
                    }
                };

                validationSets
                    .Setup(x => x.GetAll())
                    .Returns(() => new[] { validationSet }.AsQueryable());

                var validationKey = Guid.Parse("22222222-2222-2222-2222-222222222222");
                var scanOperationStates = new Mock<IEntityRepository<ScanOperationState>>();
                scanOperationStates
                    .Setup(x => x.GetAll())
                    .Returns(() => new[]
                    {
                        new ScanOperationState { PackageValidationKey = validationKey, OperationType = 2, AttemptIndex = 0, ScanState = 4 },
                        new ScanOperationState { PackageValidationKey = validationKey, OperationType = 2, AttemptIndex = 1, ScanState = 5 },
                        new ScanOperationState { PackageValidationKey = validationKey, OperationType = 3, AttemptIndex = 1, ScanState = 2 },
                    }.AsQueryable());

                var service = CreateValidationAdminService(validationSets, packages, scanOperationStates: scanOperationStates);
                var controller = CreateController(validationAdminService: service);

                // Act
                var result = controller.GetPendingValidations() as JsonResult;

                // Assert
                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.OK, controller.Response.StatusCode);

                var response = GetResponseData<AdminPendingValidationsResponse>(result);
                Assert.Single(response.Results);

                var pkg = response.Results[0];
                Assert.Equal(1, pkg.PackageKey);
                Assert.Equal("TestPackage", pkg.PackageId);
                Assert.Equal("1.0.0", pkg.PackageVersion);
                Assert.Equal("Package", pkg.ValidatingType);
                Assert.Single(pkg.ValidationSets);

                var set = pkg.ValidationSets[0];
                Assert.Equal(100, set.Key);
                Assert.Equal("InProgress", set.ValidationSetStatus);
                Assert.Equal("2026-01-01T00:00:00.0000000Z", set.Created);
                Assert.Equal("2026-01-01T01:00:00.0000000Z", set.Updated);
                Assert.Single(set.Validations);

                var step = set.Validations[0];
                Assert.Equal("PackageSigning", step.Type);
                Assert.Equal("Incomplete", step.Status);
                Assert.Equal("2026-01-01T00:00:00.0000000Z", step.Started);
                Assert.Equal("2026-01-01T00:00:00.0000000Z", step.ValidationStatusTimestamp);
                Assert.Equal(5, step.StatusCode);
            }

            [Fact]
            public void GroupsMultipleValidationSetsByPackageKey()
            {
                // Arrange
                var packages = new Mock<IEntityRepository<Package>>();
                packages
                    .Setup(x => x.GetAll())
                    .Returns(() => new[]
                    {
                        new Package { Key = 1, PackageStatusKey = PackageStatus.Validating },
                    }.AsQueryable());

                var validationSets = new Mock<IEntityRepository<PackageValidationSet>>();
                var set1 = new PackageValidationSet
                {
                    Key = 100,
                    ValidationTrackingId = Guid.NewGuid(),
                    PackageKey = 1,
                    PackageId = "TestPackage",
                    PackageNormalizedVersion = "1.0.0",
                    ValidatingType = ValidatingType.Package,
                    ValidationSetStatus = ValidationSetStatus.Completed,
                    Created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    Updated = new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Utc),
                    PackageValidations = new List<PackageValidation>()
                };
                var set2 = new PackageValidationSet
                {
                    Key = 101,
                    ValidationTrackingId = Guid.NewGuid(),
                    PackageKey = 1,
                    PackageId = "TestPackage",
                    PackageNormalizedVersion = "1.0.0",
                    ValidatingType = ValidatingType.Package,
                    ValidationSetStatus = ValidationSetStatus.InProgress,
                    Created = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
                    Updated = new DateTime(2026, 1, 2, 1, 0, 0, DateTimeKind.Utc),
                    PackageValidations = new List<PackageValidation>()
                };

                validationSets
                    .Setup(x => x.GetAll())
                    .Returns(() => new[] { set1, set2 }.AsQueryable());

                var service = CreateValidationAdminService(validationSets, packages);
                var controller = CreateController(validationAdminService: service);

                // Act
                var result = controller.GetPendingValidations() as JsonResult;

                // Assert
                var response = GetResponseData<AdminPendingValidationsResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(2, response.Results[0].ValidationSets.Count);

                // Newest set should be first (ordered by Created descending)
                Assert.Equal(101, response.Results[0].ValidationSets[0].Key);
                Assert.Equal(100, response.Results[0].ValidationSets[1].Key);
                Assert.All(response.Results[0].ValidationSets, set => Assert.Empty(set.Validations));
            }

            [Fact]
            public void ReturnsBothPackageAndSymbolPackageValidations()
            {
                // Arrange
                var packages = new Mock<IEntityRepository<Package>>();
                packages
                    .Setup(x => x.GetAll())
                    .Returns(() => new[]
                    {
                        new Package { Key = 1, PackageStatusKey = PackageStatus.Validating },
                    }.AsQueryable());

                var symbolPackages = new Mock<IEntityRepository<SymbolPackage>>();
                symbolPackages
                    .Setup(x => x.GetAll())
                    .Returns(() => new[]
                    {
                        new SymbolPackage { Key = 2, StatusKey = PackageStatus.Validating },
                    }.AsQueryable());

                var validationSets = new Mock<IEntityRepository<PackageValidationSet>>();
                var packageSet = new PackageValidationSet
                {
                    Key = 100,
                    ValidationTrackingId = Guid.NewGuid(),
                    PackageKey = 1,
                    PackageId = "TestPackage",
                    PackageNormalizedVersion = "1.0.0",
                    ValidatingType = ValidatingType.Package,
                    ValidationSetStatus = ValidationSetStatus.InProgress,
                    Created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    Updated = new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Utc),
                    PackageValidations = new List<PackageValidation>()
                };
                var symbolSet = new PackageValidationSet
                {
                    Key = 200,
                    ValidationTrackingId = Guid.NewGuid(),
                    PackageKey = 2,
                    PackageId = "TestPackage",
                    PackageNormalizedVersion = "1.0.0",
                    ValidatingType = ValidatingType.SymbolPackage,
                    ValidationSetStatus = ValidationSetStatus.InProgress,
                    Created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    Updated = new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Utc),
                    PackageValidations = new List<PackageValidation>()
                };

                validationSets
                    .Setup(x => x.GetAll())
                    .Returns(() => new[] { packageSet, symbolSet }.AsQueryable());

                var service = CreateValidationAdminService(validationSets, packages, symbolPackages);
                var controller = CreateController(validationAdminService: service);

                // Act
                var result = controller.GetPendingValidations() as JsonResult;

                // Assert
                var response = GetResponseData<AdminPendingValidationsResponse>(result);
                Assert.Equal(2, response.Results.Count);

                var packageResult = response.Results.Single(r => r.ValidatingType == "Package");
                Assert.Equal(1, packageResult.PackageKey);
                Assert.Single(packageResult.ValidationSets);

                var symbolResult = response.Results.Single(r => r.ValidatingType == "SymbolPackage");
                Assert.Equal(2, symbolResult.PackageKey);
                Assert.Single(symbolResult.ValidationSets);
            }
        }

        public class TheRevalidatePackageMethod
        {
            [Fact]
            public async Task Returns400WhenModelStateIsInvalidAsync()
            {
                var controller = CreateController();
                controller.ModelState.AddModelError("Packages", "The packages field is required.");

                var result = await controller.RevalidatePackageAsync(new AdminRevalidatePackageRequest()) as JsonResult;

                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);
            }

            [Fact]
            public async Task ReturnsAcceptedForValidPackageAsync()
            {
                // Arrange
                var packageService = new Mock<IPackageService>();
                var validationService = new Mock<IValidationService>();
                var package = new Package
                {
                    PackageRegistration = new PackageRegistration { Id = "TestPackage" },
                    Version = "1.0.0",
                    PackageStatusKey = PackageStatus.Available
                };

                packageService
                    .Setup(s => s.FindPackageByIdAndVersionStrict("TestPackage", "1.0.0"))
                    .Returns(package);

                var controller = CreateController(
                    packageService: packageService,
                    validationService: validationService);

                var request = new AdminRevalidatePackageRequest
                {
                    Packages =
                    [
                        new AdminRevalidatePackageEntry { Id = "TestPackage", Version = "1.0.0", ValidatingType = "Package" }
                    ],
                    Reason = "test"
                };

                // Act
                var result = await controller.RevalidatePackageAsync(request) as JsonResult;

                // Assert
                Assert.NotNull(result);
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminRevalidatePackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminRevalidatePackageStatus.Accepted, response.Results[0].Status);
                Assert.Equal("Package", response.Results[0].ValidatingType);

                validationService.Verify(s => s.RevalidateAsync(package), Times.Once);
            }

            [Fact]
            public async Task ReturnsNotFoundForMissingPackageAsync()
            {
                // Arrange
                var packageService = new Mock<IPackageService>();
                packageService
                    .Setup(s => s.FindPackageByIdAndVersionStrict("Missing", "1.0.0"))
                    .Returns((Package)null);

                var controller = CreateController(packageService: packageService);

                var request = new AdminRevalidatePackageRequest
                {
                    Packages =
                    [
                        new AdminRevalidatePackageEntry { Id = "Missing", Version = "1.0.0", ValidatingType = "Package" }
                    ],
                    Reason = "test"
                };

                // Act
                var result = await controller.RevalidatePackageAsync(request) as JsonResult;

                // Assert
                Assert.Equal((int)HttpStatusCode.BadRequest, controller.Response.StatusCode);

                var response = GetResponseData<AdminRevalidatePackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminRevalidatePackageStatus.NotFound, response.Results[0].Status);
            }

            [Fact]
            public async Task ReturnsNotFoundForDeletedPackageAsync()
            {
                // Arrange
                var packageService = new Mock<IPackageService>();
                packageService
                    .Setup(s => s.FindPackageByIdAndVersionStrict("Deleted", "1.0.0"))
                    .Returns(new Package
                    {
                        PackageRegistration = new PackageRegistration { Id = "Deleted" },
                        Version = "1.0.0",
                        PackageStatusKey = PackageStatus.Deleted
                    });

                var controller = CreateController(packageService: packageService);

                var request = new AdminRevalidatePackageRequest
                {
                    Packages =
                    [
                        new AdminRevalidatePackageEntry { Id = "Deleted", Version = "1.0.0", ValidatingType = "Package" }
                    ],
                    Reason = "test"
                };

                // Act
                var result = await controller.RevalidatePackageAsync(request) as JsonResult;

                // Assert
                var response = GetResponseData<AdminRevalidatePackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminRevalidatePackageStatus.NotFound, response.Results[0].Status);
            }

            [Fact]
            public async Task ReturnsAcceptedForValidSymbolPackageAsync()
            {
                // Arrange
                var packageService = new Mock<IPackageService>();
                var validationService = new Mock<IValidationService>();

                var symbolPackage = new SymbolPackage
                {
                    Key = 1,
                    StatusKey = PackageStatus.Available,
                    Created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                };

                var package = new Package
                {
                    PackageRegistration = new PackageRegistration { Id = "TestPackage" },
                    Version = "1.0.0",
                    PackageStatusKey = PackageStatus.Available,
                    SymbolPackages = new List<SymbolPackage> { symbolPackage }
                };
                symbolPackage.Package = package;

                packageService
                    .Setup(s => s.FindPackageByIdAndVersionStrict("TestPackage", "1.0.0"))
                    .Returns(package);

                var controller = CreateController(
                    packageService: packageService,
                    validationService: validationService);

                var request = new AdminRevalidatePackageRequest
                {
                    Packages =
                    [
                        new AdminRevalidatePackageEntry { Id = "TestPackage", Version = "1.0.0", ValidatingType = "SymbolPackage" }
                    ],
                    Reason = "test"
                };

                // Act
                var result = await controller.RevalidatePackageAsync(request) as JsonResult;

                // Assert
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminRevalidatePackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminRevalidatePackageStatus.Accepted, response.Results[0].Status);
                Assert.Equal("SymbolPackage", response.Results[0].ValidatingType);

                validationService.Verify(s => s.RevalidateAsync(symbolPackage), Times.Once);
            }

            [Fact]
            public async Task ReturnsNotFoundForDeletedSymbolPackageAsync()
            {
                // Arrange
                var packageService = new Mock<IPackageService>();

                var symbolPackage = new SymbolPackage
                {
                    Key = 1,
                    StatusKey = PackageStatus.Deleted,
                    Created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                };

                var package = new Package
                {
                    PackageRegistration = new PackageRegistration { Id = "TestPackage" },
                    Version = "1.0.0",
                    PackageStatusKey = PackageStatus.Available,
                    SymbolPackages = new List<SymbolPackage> { symbolPackage }
                };
                symbolPackage.Package = package;

                packageService
                    .Setup(s => s.FindPackageByIdAndVersionStrict("TestPackage", "1.0.0"))
                    .Returns(package);

                var controller = CreateController(packageService: packageService);

                var request = new AdminRevalidatePackageRequest
                {
                    Packages =
                    [
                        new AdminRevalidatePackageEntry { Id = "TestPackage", Version = "1.0.0", ValidatingType = "SymbolPackage" }
                    ],
                    Reason = "test"
                };

                // Act
                var result = await controller.RevalidatePackageAsync(request) as JsonResult;

                // Assert
                var response = GetResponseData<AdminRevalidatePackageResponse>(result);
                Assert.Single(response.Results);
                Assert.Equal(AdminRevalidatePackageStatus.NotFound, response.Results[0].Status);
            }

            [Fact]
            public async Task HandlesMixedPackageAndSymbolPackageEntriesAsync()
            {
                // Arrange
                var packageService = new Mock<IPackageService>();
                var validationService = new Mock<IValidationService>();

                var symbolPackage = new SymbolPackage
                {
                    Key = 1,
                    StatusKey = PackageStatus.Validating,
                    Created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                };

                var package = new Package
                {
                    PackageRegistration = new PackageRegistration { Id = "TestPackage" },
                    Version = "1.0.0",
                    PackageStatusKey = PackageStatus.Available,
                    SymbolPackages = new List<SymbolPackage> { symbolPackage }
                };
                symbolPackage.Package = package;

                packageService
                    .Setup(s => s.FindPackageByIdAndVersionStrict("TestPackage", "1.0.0"))
                    .Returns(package);
                packageService
                    .Setup(s => s.FindPackageByIdAndVersionStrict("Missing", "2.0.0"))
                    .Returns((Package)null);

                var controller = CreateController(
                    packageService: packageService,
                    validationService: validationService);

                var request = new AdminRevalidatePackageRequest
                {
                    Packages =
                    [
                        new AdminRevalidatePackageEntry { Id = "TestPackage", Version = "1.0.0", ValidatingType = "Package" },
                        new AdminRevalidatePackageEntry { Id = "TestPackage", Version = "1.0.0", ValidatingType = "SymbolPackage" },
                        new AdminRevalidatePackageEntry { Id = "Missing", Version = "2.0.0", ValidatingType = "Package" },
                    ],
                    Reason = "test"
                };

                // Act
                var result = await controller.RevalidatePackageAsync(request) as JsonResult;

                // Assert
                Assert.Equal((int)HttpStatusCode.Accepted, controller.Response.StatusCode);

                var response = GetResponseData<AdminRevalidatePackageResponse>(result);
                Assert.Equal(3, response.Results.Count);
                Assert.Equal(AdminRevalidatePackageStatus.Accepted, response.Results[0].Status);
                Assert.Equal(AdminRevalidatePackageStatus.Accepted, response.Results[1].Status);
                Assert.Equal(AdminRevalidatePackageStatus.NotFound, response.Results[2].Status);

                validationService.Verify(s => s.RevalidateAsync(package), Times.Once);
                validationService.Verify(s => s.RevalidateAsync(symbolPackage), Times.Once);
            }

            [Fact]
            public async Task DeduplicatesEntriesAsync()
            {
                // Arrange
                var packageService = new Mock<IPackageService>();
                var validationService = new Mock<IValidationService>();
                var package = new Package
                {
                    PackageRegistration = new PackageRegistration { Id = "TestPackage" },
                    Version = "1.0.0",
                    PackageStatusKey = PackageStatus.Available
                };

                packageService
                    .Setup(s => s.FindPackageByIdAndVersionStrict("TestPackage", "1.0.0"))
                    .Returns(package);

                var controller = CreateController(
                    packageService: packageService,
                    validationService: validationService);

                var request = new AdminRevalidatePackageRequest
                {
                    Packages =
                    [
                        new AdminRevalidatePackageEntry { Id = "TestPackage", Version = "1.0.0", ValidatingType = "Package" },
                        new AdminRevalidatePackageEntry { Id = "TestPackage", Version = "1.0.0", ValidatingType = "Package" },
                    ],
                    Reason = "test"
                };

                // Act
                var result = await controller.RevalidatePackageAsync(request) as JsonResult;

                // Assert
                var response = GetResponseData<AdminRevalidatePackageResponse>(result);
                Assert.Single(response.Results);

                validationService.Verify(s => s.RevalidateAsync(package), Times.Once);
            }
        }
    }
}
