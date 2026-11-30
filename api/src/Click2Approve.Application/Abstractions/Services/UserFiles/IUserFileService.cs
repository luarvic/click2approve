using Click2Approve.Application.Models.Commands.UserFiles;
using Click2Approve.Application.Models.Files;
using Click2Approve.Domain.Models;

namespace Click2Approve.Application.Abstractions.Services.UserFiles;

/// <summary>
/// Defines a contract for a service that manages user files.
/// </summary>
public interface IUserFileService
{
    Task<IList<UserFileResult>> UploadAsync(AppUser user, UploadUserFilesCommand command, CancellationToken cancellationToken);
    Task<List<UserFile>> AttachAsync(AppUser user, IReadOnlyCollection<Guid> globalIds, CancellationToken cancellationToken);
    Task ScheduleUnattachedForDeletionAsync(IReadOnlyCollection<Guid> globalIds, CancellationToken cancellationToken);
    /// <summary>Gets an attachment visible to the user through the specified request or task.</summary>
    Task<UserFile> GetDownloadAttachmentAsync(AppUser user, AttachmentSource source, Guid parentId, Guid fileId,
        CancellationToken cancellationToken);

    /// <summary>Authorizes the download and opens the attachment. The caller owns the returned stream.</summary>
    Task<(string Filename, Stream Content)> OpenDownloadAsync(AppUser user, AttachmentSource source, Guid parentId,
        Guid fileId, CancellationToken cancellationToken);

    Task<(string Filename, byte[] Bytes)> DownloadApprovalRequestAttachmentAsync(AppUser user, Guid globalId, Guid approvalRequestGlobalId, CancellationToken cancellationToken);
    Task<(string Filename, byte[] Bytes)> DownloadApprovalRequestAttachmentForTaskAsync(
        AppUser user,
        Guid globalId,
        Guid approvalRequestTaskGlobalId,
        CancellationToken cancellationToken);
    Task<(string Filename, byte[] Bytes)> DownloadApprovalRequestTaskAttachmentAsync(
        AppUser user,
        Guid globalId,
        Guid approvalRequestTaskGlobalId,
        CancellationToken cancellationToken);
    Task<(string Filename, byte[] Bytes)> DownloadDiscussionMessageAttachmentAsync(
        AppUser user,
        Guid globalId,
        Guid discussionMessageGlobalId,
        CancellationToken cancellationToken);
    Task DeleteAsync(AppUser user, Guid globalId, CancellationToken cancellationToken);
}
