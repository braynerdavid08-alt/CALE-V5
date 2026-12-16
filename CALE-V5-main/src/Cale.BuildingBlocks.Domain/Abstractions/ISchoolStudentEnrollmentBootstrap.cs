namespace Cale.BuildingBlocks.Domain.Abstractions;

/// <summary>
/// Ensures a school-linked student has a Pending enrollment row for formación.
/// </summary>
public interface ISchoolStudentEnrollmentBootstrap
{
    Task EnsurePendingAsync(
        int schoolUserId,
        int studentUserId,
        CancellationToken ct = default,
        StudentOnboardingSeed? seed = null);

    /// <summary>
    /// Recreates a missing enrollment for a student whose SchoolId already matches.
    /// If the student already reserved or attended classes in that school, restores Active.
    /// </summary>
    Task EnsureLinkedAsync(
        int schoolUserId,
        int studentUserId,
        CancellationToken ct = default);
}
