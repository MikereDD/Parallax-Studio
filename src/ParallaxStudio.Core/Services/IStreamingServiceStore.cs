using ParallaxStudio.Core.Models;

namespace ParallaxStudio.Core.Services;

public interface IStreamingServiceStore
{
    Task<IReadOnlyList<StreamingServiceEntry>> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(IReadOnlyList<StreamingServiceEntry> services, CancellationToken cancellationToken = default);
    string GetProfileDirectory(string serviceId);
    bool HasProfileData(string serviceId);
    Task DeleteProfileDataAsync(string serviceId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PreservedServiceProfile>> ListPreservedProfilesAsync(IReadOnlyCollection<string> activeServiceIds, CancellationToken cancellationToken = default);
    Task RecordPreservedProfileAsync(StreamingServiceEntry entry, CancellationToken cancellationToken = default);
    Task RemovePreservedMetadataAsync(string serviceId, CancellationToken cancellationToken = default);
}
