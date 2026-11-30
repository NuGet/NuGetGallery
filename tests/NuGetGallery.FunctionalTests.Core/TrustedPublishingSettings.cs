namespace NuGetGallery.FunctionalTests
{
    public sealed class TrustedPublishingSettings
    {
        public string Environment { get; set; }
        public string Audience { get; set; }
        public string[] AllowedGalleryHosts { get; set; }

        public PublishingIdentitySettings Account { get; set; }
        public PublishingIdentitySettings AdminOrganization { get; set; }
        public PublishingIdentitySettings CollaboratorOrganization { get; set; }

        public sealed class PublishingIdentitySettings
        {
            public string ManagedIdentityClientId { get; set; }
            public string PolicyUsername { get; set; }
        }
    }
}