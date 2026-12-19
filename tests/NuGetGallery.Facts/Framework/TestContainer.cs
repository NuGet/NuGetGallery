// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.Web;
using System.Web.Mvc;
using System.Web.Routing;
using Autofac;
using Moq;
using NuGet.Services.Entities;
using NuGetGallery.Configuration;

namespace NuGetGallery.Framework
{
    public class TestContainer : IDisposable
    {
        private readonly Stack<ILifetimeScope> _scopes = new Stack<ILifetimeScope>();

        public ILifetimeScope Container { get; private set; }

        public TestContainer() : this(UnitTestBindings.CreateContainer(autoMock: true)) { }

        protected TestContainer(IContainer container)
        {
            Container = container;
            _scopes.Push(container);
        }

        protected TController GetController<TController>()
            where TController : Controller
        {
            var c = Container.Resolve<TController>();

            Container.InjectMockProperties(Mock.Get(c));

            c.ControllerContext = new ControllerContext(
                new RequestContext(Container.Resolve<HttpContextBase>(), new RouteData()), c);

            var routeCollection = new RouteCollection();
            Routes.RegisterRoutes(routeCollection);
            c.Url = new UrlHelper(c.ControllerContext.RequestContext, routeCollection);

            var appCtrl = c as AppController;
            if (appCtrl != null)
            {
                appCtrl.SetOwinContextOverride(Fakes.CreateOwinContext());
                appCtrl.NuGetContext.Config = GetConfigurationService();
            }

            return c;
        }

        protected TestGalleryConfigurationService GetConfigurationService()
        {
            return Container.Resolve<IGalleryConfigurationService>() as TestGalleryConfigurationService;
        }

        protected TService GetService<TService>()
        {
            return Get<TService>();
        }

        protected FakeEntitiesContext GetFakeContext()
        {
            var fakeContext = Container.Resolve<IEntitiesContext>() as FakeEntitiesContext;

            if (fakeContext == null)
            {
                fakeContext = new FakeEntitiesContext();
            }

            AddOverrides(builder =>
            {
                builder.RegisterInstance(fakeContext).As<IEntitiesContext>();
                builder.RegisterInstance(new EntityRepository<Package>(fakeContext)).As<IEntityRepository<Package>>();
                builder.RegisterInstance(new EntityRepository<PackageOwnerRequest>(fakeContext)).As<IEntityRepository<PackageOwnerRequest>>();
                builder.RegisterInstance(new EntityRepository<PackageRegistration>(fakeContext)).As<IEntityRepository<PackageRegistration>>();
                builder.RegisterInstance(new EntityRepository<PackageRename>(fakeContext)).As<IEntityRepository<PackageRename>>();
            });

            return fakeContext;
        }

        protected T Get<T>()
        {
            if (typeof(Controller).IsAssignableFrom(typeof(T)))
            {
                throw new InvalidOperationException("Use GetController<T> to get a controller instance");
            }

            return Container.Resolve<T>();
        }

        protected Mock<T> GetMock<T>() where T : class
        {
            bool registerMock = false;
            if (Container.IsRegistered(typeof(T)))
            {
                try
                {
                    Mock.Get(Container.Resolve<T>());
                }
                catch
                {
                    registerMock = true;
                }
            }

            if (registerMock || !Container.IsRegistered(typeof(T)))
            {
                var mockInstance = (new Mock<T>() { CallBase = true }).Object;

                AddOverrides(builder => builder.RegisterInstance(mockInstance).As<T>());
            }

            T instance = Container.Resolve<T>();
            return Mock.Get(instance);
        }

        private void AddOverrides(Action<ContainerBuilder> configure)
        {
            Container = Container.BeginLifetimeScope(configure);
            _scopes.Push(Container);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                while (_scopes.Count > 0)
                {
                    _scopes.Pop().Dispose();
                }

                Container = null;
            }
        }

        public void Dispose()
        {
            this.Dispose(true);
        }
    }
}