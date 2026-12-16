using Cale.BuildingBlocks.Domain.Abstractions;
using Cale.BuildingBlocks.Domain.Auth;
using Cale.BuildingBlocks.Domain.Engagement;
using Cale.BuildingBlocks.Domain.Exceptions;
using Cale.BuildingBlocks.Domain.Time;
using Cale.BuildingBlocks.Infrastructure.Persistence;
using Cale.Modules.Identity.Application.Abstractions;
using Cale.Modules.TheoreticalTraining.Application.DTOs;
using Cale.Modules.TheoreticalTraining.Domain;
using Microsoft.EntityFrameworkCore;

namespace Cale.Modules.TheoreticalTraining.Application;

public sealed class PracticalTrainingService
{
    private readonly CaleDbContext _db;
    private readonly IUserStore _users;
    private readonly TheoryTrainingService _theory;
    private readonly ITrainingEligibilityService _eligibility;
    private readonly ISchoolMembershipGuard _membership;
    private readonly INotificationPublisher _notifications;
    private readonly IClock _clock;

    public PracticalTrainingService(
        CaleDbContext db,
        IUserStore users,
        TheoryTrainingService theory,
        ITrainingEligibilityService eligibility,
        ISchoolMembershipGuard membership,
        INotificationPublisher notifications,
        IClock clock)
    {
        _db = db;
        _users = users;
        _theory = theory;
        _eligibility = eligibility;
        _membership = membership;
        _notifications = notifications;
        _clock = clock;
    }

    public async Task<IReadOnlyList<PracticalVehicleDto>> ListVehiclesAsync(
        int schoolUserId,
        bool activeOnly,
        CancellationToken ct)
    {
        var query = _db.Set<PracticalVehicle>().Where(x => x.SchoolUserId == schoolUserId);
        if (activeOnly)
        {
            query = query.Where(x => x.IsActive);
        }

        return await query
            .OrderBy(x => x.Label)
            .Select(x => new PracticalVehicleDto(x.Id, x.Label, x.Plate, x.IsActive))
            .ToListAsync(ct);
    }

    public async Task<PracticalVehicleDto> SaveVehicleAsync(
        int schoolUserId,
        int? id,
        SavePracticalVehicleRequest request,
        CancellationToken ct)
    {
        await _membership.EnsureActiveAsync(schoolUserId, ct);
        var now = _clock.UtcNow;
        PracticalVehicle entity;
        if (id is > 0)
        {
            entity = await _db.Set<PracticalVehicle>()
                .FirstOrDefaultAsync(x => x.Id == id && x.SchoolUserId == schoolUserId, ct)
                ?? throw new NotFoundException("Vehículo no encontrado.", "vehicle_not_found");
        }
        else
        {
            entity = new PracticalVehicle { SchoolUserId = schoolUserId, CreatedAt = now };
            await _db.Set<PracticalVehicle>().AddAsync(entity, ct);
        }

        entity.Label = request.Label.Trim();
        entity.Plate = string.IsNullOrWhiteSpace(request.Plate) ? null : request.Plate.Trim().ToUpperInvariant();
        entity.IsActive = request.IsActive;
        entity.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return new PracticalVehicleDto(entity.Id, entity.Label, entity.Plate, entity.IsActive);
    }

    public async Task<IReadOnlyList<PracticalLessonSessionDto>> ListSchoolLessonsAsync(
        int schoolUserId,
        DateOnly? weekStart,
        int? instructorUserId,
        int? vehicleId,
        CancellationToken ct)
    {
        var start = weekStart ?? StartOfWeek(ColombiaTime.TodayInColombia());
        var end = start.AddDays(6);
        var query = _db.Set<PracticalLessonSession>()
            .Include(x => x.Vehicle)
            .Where(x => x.SchoolUserId == schoolUserId
                && x.SessionDate >= start
                && x.SessionDate <= end
                && x.Status != PracticalLessonStatuses.Cancelled);

        if (instructorUserId is > 0)
        {
            query = query.Where(x => x.InstructorUserId == instructorUserId);
        }

        if (vehicleId is > 0)
        {
            query = query.Where(x => x.VehicleId == vehicleId);
        }

        var sessions = await query
            .OrderBy(x => x.SessionDate)
            .ThenBy(x => x.StartTime)
            .ToListAsync(ct);

        var result = new List<PracticalLessonSessionDto>();
        foreach (var s in sessions)
        {
            result.Add(await MapLessonAsync(s, null, includeAssignment: true, ct));
        }

        return result;
    }

    public async Task<IReadOnlyList<PracticalSchedulingStudentDto>> ListSchedulingStudentsAsync(
        int schoolUserId,
        CancellationToken ct)
    {
        var enrollments = await _db.Set<SchoolStudentEnrollment>()
            .Where(x => x.SchoolUserId == schoolUserId
                && x.PracticalAuthorized
                && StudentEnrollmentStatuses.CanReserveStatuses.Contains(x.Status))
            .OrderBy(x => x.StudentUserId)
            .ToListAsync(ct);

        var result = new List<PracticalSchedulingStudentDto>();
        foreach (var enrollment in enrollments)
        {
            var user = await _users.GetByIdAsync(enrollment.StudentUserId, ct);
            var eligibility = await _theory.GetPracticalEligibilityAsync(
                schoolUserId,
                enrollment.StudentUserId,
                ct);
            var progress = await GetStudentLessonProgressAsync(
                schoolUserId,
                enrollment.StudentUserId,
                enrollment.LicenseCategories,
                ct);

            result.Add(new PracticalSchedulingStudentDto(
                enrollment.StudentUserId,
                user?.Name ?? $"Estudiante {enrollment.StudentUserId}",
                enrollment.LicenseCategories,
                progress.Completed,
                progress.Required,
                progress.NextNumber,
                eligibility.CanBookPractical,
                eligibility.BlockReason,
                progress.PracticeRequired,
                progress.CanBookExam && eligibility.CanBookPractical));
        }

        return result.OrderBy(x => x.StudentName).ToList();
    }

    public async Task<PracticalLessonSessionDto> QuickAssignAsync(
        int schoolUserId,
        QuickAssignPracticalRequest request,
        CancellationToken ct)
    {
        await _membership.EnsureActiveAsync(schoolUserId, ct);
        if (request.SessionDate.DayOfWeek == DayOfWeek.Sunday)
        {
            throw new DomainException("No se programan clases los domingos.", 400, "sunday_disabled");
        }

        await _eligibility.EnsureLinkedEnrollmentAsync(schoolUserId, request.StudentUserId, ct);
        var enrollment = await _db.Set<SchoolStudentEnrollment>()
            .FirstOrDefaultAsync(x => x.SchoolUserId == schoolUserId
                && x.StudentUserId == request.StudentUserId, ct)
            ?? throw new DomainException("El estudiante no está inscrito en la escuela.", 400, "student_not_enrolled");

        if (!StudentEnrollmentStatuses.CanReserve.Contains(enrollment.Status))
        {
            throw new DomainException(
                "El estudiante debe estar autorizado para asignar clases.",
                400,
                "student_not_authorized");
        }

        if (!enrollment.PracticalAuthorized)
        {
            throw new DomainException(
                "El estudiante no está autorizado para clases de manejo.",
                400,
                "practical_not_authorized");
        }

        await _eligibility.EnsureNoBalanceDueAsync(schoolUserId, request.StudentUserId, ct);

        var start = ParseTime(request.StartTime);
        var end = ParseTime(request.EndTime);
        if (end <= start)
        {
            throw new DomainException("La hora de fin debe ser posterior al inicio.", 400, "invalid_time_range");
        }

        var kind = PracticalSessionKinds.Normalize(request.Kind);
        EnsureExamDuration(kind, start, end);

        var session = await _db.Set<PracticalLessonSession>()
            .Include(x => x.Vehicle)
            .FirstOrDefaultAsync(x => x.SchoolUserId == schoolUserId
                && x.SessionDate == request.SessionDate
                && x.StartTime == start
                && x.InstructorUserId == request.InstructorUserId
                && x.VehicleId == request.VehicleId
                && x.Status != PracticalLessonStatuses.Cancelled, ct);

        var assignKind = session is null
            ? kind
            : PracticalSessionKinds.Normalize(session.Kind);
        if (PracticalSessionKinds.IsExam(assignKind))
        {
            await EnsureStudentCanTakeExamAsync(
                schoolUserId,
                request.StudentUserId,
                enrollment.LicenseCategories,
                enrollment.PracticalAuthorized,
                ct);
        }

        var now = _clock.UtcNow;
        if (session is null)
        {
            session = await CreateLessonInternalAsync(
                schoolUserId,
                request.SessionDate,
                start,
                end,
                request.InstructorUserId,
                request.VehicleId,
                capacity: PracticalScheduleLimits.SeatsPerSlot,
                notes: null,
                assignKind,
                ct);
        }
        else
        {
            await EnsureNoScheduleConflictAsync(
                schoolUserId,
                request.SessionDate,
                start,
                end,
                request.InstructorUserId,
                request.VehicleId,
                session.Id,
                ct);
        }

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        if (_db.Database.IsNpgsql())
        {
            await _db.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock(@p0)",
                new object[] { session.Id },
                ct);
        }

        var existingReservation = await _db.Set<PracticalLessonReservation>()
            .FirstOrDefaultAsync(x => x.LessonSessionId == session.Id
                && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status), ct);

        if (existingReservation is not null)
        {
            if (existingReservation.StudentUserId == request.StudentUserId)
            {
                await tx.CommitAsync(ct);
                return await MapLessonAsync(session, null, includeAssignment: true, ct);
            }

            throw new DomainException(
                "Ese horario ya tiene un estudiante asignado.",
                400,
                "slot_taken");
        }

        var studentConflict = await _db.Set<PracticalLessonReservation>()
            .Include(x => x.LessonSession)
            .AnyAsync(x => x.StudentUserId == request.StudentUserId
                && x.LessonSession!.SchoolUserId == schoolUserId
                && x.LessonSession.SessionDate == request.SessionDate
                && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status), ct);
        if (studentConflict)
        {
            throw new DomainException(
                "El estudiante ya tiene una clase o examen ese día.",
                400,
                "student_day_taken");
        }

        await _db.Set<PracticalLessonReservation>().AddAsync(new PracticalLessonReservation
        {
            LessonSessionId = session.Id,
            StudentUserId = request.StudentUserId,
            Status = PracticalReservationStatuses.Reserved,
            ReservedAt = now,
            CreatedAt = now,
            UpdatedAt = now
        }, ct);
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await _notifications.NotifyUserAsync(
            request.StudentUserId,
            "Clase de manejo asignada",
            $"Tu escuela te asignó un cupo el {session.SessionDate:dd/MM/yyyy} a las {session.StartTime:HH:mm}.",
            NotificationTypes.TheoryClass,
            null,
            "practical_assign",
            session.Id,
            ct);

        return await MapLessonAsync(session, null, includeAssignment: true, ct);
    }

    public async Task UnassignStudentAsync(int schoolUserId, int lessonId, CancellationToken ct)
    {
        await _membership.EnsureActiveAsync(schoolUserId, ct);
        await RequireLessonAsync(schoolUserId, lessonId, ct);
        var reservations = await _db.Set<PracticalLessonReservation>()
            .Where(x => x.LessonSessionId == lessonId
                && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status))
            .ToListAsync(ct);

        var now = _clock.UtcNow;
        foreach (var reservation in reservations)
        {
            reservation.Status = PracticalReservationStatuses.CancelledBySchool;
            reservation.CancelledAt = now;
            reservation.UpdatedAt = now;
        }

        await _db.SaveChangesAsync(ct);
    }

    public async Task<int> DuplicatePreviousWeekAsync(
        int schoolUserId,
        DuplicatePracticalWeekRequest request,
        CancellationToken ct)
    {
        await _membership.EnsureActiveAsync(schoolUserId, ct);
        var targetStart = StartOfWeek(request.WeekStart);
        var sourceStart = targetStart.AddDays(-7);
        var sourceEnd = sourceStart.AddDays(6);

        var sourceSessions = await _db.Set<PracticalLessonSession>()
            .Where(x => x.SchoolUserId == schoolUserId
                && x.InstructorUserId == request.InstructorUserId
                && x.VehicleId == request.VehicleId
                && x.SessionDate >= sourceStart
                && x.SessionDate <= sourceEnd
                && x.Status != PracticalLessonStatuses.Cancelled)
            .OrderBy(x => x.SessionDate)
            .ThenBy(x => x.StartTime)
            .ToListAsync(ct);

        if (sourceSessions.Count == 0)
        {
            return 0;
        }

        var created = 0;
        foreach (var source in sourceSessions)
        {
            var targetDate = source.SessionDate.AddDays(7);
            if (targetDate.DayOfWeek == DayOfWeek.Sunday)
            {
                continue;
            }

            var exists = await _db.Set<PracticalLessonSession>()
                .AnyAsync(x => x.SchoolUserId == schoolUserId
                    && x.SessionDate == targetDate
                    && x.StartTime == source.StartTime
                    && x.InstructorUserId == request.InstructorUserId
                    && x.VehicleId == request.VehicleId
                    && x.Status != PracticalLessonStatuses.Cancelled, ct);
            if (exists)
            {
                continue;
            }

            await CreateLessonInternalAsync(
                schoolUserId,
                targetDate,
                source.StartTime,
                source.EndTime,
                request.InstructorUserId,
                request.VehicleId,
                PracticalScheduleLimits.SeatsPerSlot,
                source.Notes,
                PracticalSessionKinds.Normalize(source.Kind),
                ct);
            created++;
        }

        return created;
    }

    public async Task<PracticalLessonSessionDto> CreateLessonAsync(
        int schoolUserId,
        CreatePracticalLessonRequest request,
        CancellationToken ct)
    {
        await _membership.EnsureActiveAsync(schoolUserId, ct);
        if (request.SessionDate.DayOfWeek == DayOfWeek.Sunday)
        {
            throw new DomainException("No se programan clases los domingos.", 400, "sunday_disabled");
        }

        var start = ParseTime(request.StartTime);
        var end = ParseTime(request.EndTime);
        if (end <= start)
        {
            throw new DomainException("La hora de fin debe ser posterior al inicio.", 400, "invalid_time_range");
        }

        var kind = PracticalSessionKinds.Normalize(request.Kind);
        EnsureExamDuration(kind, start, end);

        var session = await CreateLessonInternalAsync(
            schoolUserId,
            request.SessionDate,
            start,
            end,
            request.InstructorUserId,
            request.VehicleId,
            PracticalScheduleLimits.SeatsPerSlot,
            string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            kind,
            ct);

        return await MapLessonAsync(session, null, includeAssignment: true, ct);
    }

    public async Task<PracticalLessonSessionDto> UpdateLessonAsync(
        int schoolUserId,
        int lessonId,
        UpdatePracticalLessonRequest request,
        CancellationToken ct)
    {
        await _membership.EnsureActiveAsync(schoolUserId, ct);
        var session = await RequireLessonAsync(schoolUserId, lessonId, ct);

        if (session.Status == PracticalLessonStatuses.Cancelled)
        {
            throw new DomainException("Este cupo está cancelado.", 400, "lesson_cancelled");
        }

        var startUtc = ColombiaTime.ToUtc(session.SessionDate, session.StartTime);
        if (_clock.UtcNow >= startUtc)
        {
            throw new DomainException(
                "No puedes editar un cupo que ya comenzó.",
                400,
                "lesson_already_started");
        }

        if (request.SessionDate.DayOfWeek == DayOfWeek.Sunday)
        {
            throw new DomainException("No se programan clases los domingos.", 400, "sunday_disabled");
        }

        var start = ParseTime(request.StartTime);
        var end = ParseTime(request.EndTime);
        if (end <= start)
        {
            throw new DomainException("La hora de fin debe ser posterior al inicio.", 400, "invalid_time_range");
        }

        var kind = PracticalSessionKinds.Normalize(request.Kind ?? session.Kind);
        EnsureExamDuration(kind, start, end);

        var vehicle = await _db.Set<PracticalVehicle>()
            .FirstOrDefaultAsync(x => x.Id == request.VehicleId && x.SchoolUserId == schoolUserId && x.IsActive, ct)
            ?? throw new DomainException("Vehículo no válido.", 400, "invalid_vehicle");
        var instructor = await _users.GetByIdAsync(request.InstructorUserId, ct)
            ?? throw new DomainException("Instructor no válido.", 400, "invalid_instructor");
        if (instructor.SchoolId != schoolUserId || instructor.Role != Roles.Teacher)
        {
            throw new DomainException("El instructor no pertenece a la escuela.", 400, "invalid_instructor");
        }

        await EnsureNoScheduleConflictAsync(
            schoolUserId,
            request.SessionDate,
            start,
            end,
            request.InstructorUserId,
            request.VehicleId,
            excludeLessonId: session.Id,
            ct);

        await EnsureInstructorDailyHourLimitAsync(
            schoolUserId,
            request.SessionDate,
            start,
            end,
            request.InstructorUserId,
            excludeLessonId: session.Id,
            ct);

        session.SessionDate = request.SessionDate;
        session.StartTime = start;
        session.EndTime = end;
        session.InstructorUserId = request.InstructorUserId;
        session.VehicleId = vehicle.Id;
        session.Kind = kind;
        session.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        session.UpdatedAt = _clock.UtcNow;

        await _db.SaveChangesAsync(ct);
        return await MapLessonAsync(session, null, includeAssignment: true, ct);
    }

    public async Task<BulkCreatePracticalLessonsResult> BulkCreateLessonsAsync(
        int schoolUserId,
        BulkCreatePracticalLessonsRequest request,
        CancellationToken ct)
    {
        await _membership.EnsureActiveAsync(schoolUserId, ct);

        if (request.ToDate < request.FromDate)
        {
            throw new DomainException("La fecha final debe ser posterior o igual a la inicial.", 400, "invalid_date_range");
        }

        if (request.ToDate.DayNumber - request.FromDate.DayNumber > 366)
        {
            throw new DomainException("El rango máximo es de un año.", 400, "range_too_long");
        }

        var days = (request.DaysOfWeek ?? Array.Empty<int>())
            .Where(d => d is >= 0 and <= 6)
            .Distinct()
            .ToHashSet();
        if (days.Count == 0)
        {
            throw new DomainException("Selecciona al menos un día de la semana.", 400, "days_required");
        }

        var start = ParseTime(request.StartTime);
        var end = ParseTime(request.EndTime);
        if (end <= start)
        {
            throw new DomainException("La hora de fin debe ser posterior al inicio.", 400, "invalid_time_range");
        }

        var kind = PracticalSessionKinds.Normalize(request.Kind);
        EnsureExamDuration(kind, start, end);

        var capacity = PracticalScheduleLimits.SeatsPerSlot;
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        var today = ColombiaTime.TodayInColombia();
        var from = request.FromDate < today ? today : request.FromDate;

        // Validate instructor + vehicle once up front.
        _ = await _db.Set<PracticalVehicle>()
            .FirstOrDefaultAsync(x => x.Id == request.VehicleId && x.SchoolUserId == schoolUserId && x.IsActive, ct)
            ?? throw new DomainException("Vehículo no válido.", 400, "invalid_vehicle");
        var instructor = await _users.GetByIdAsync(request.InstructorUserId, ct)
            ?? throw new DomainException("Instructor no válido.", 400, "invalid_instructor");
        if (instructor.SchoolId != schoolUserId || instructor.Role != Roles.Teacher)
        {
            throw new DomainException("El instructor no pertenece a la escuela.", 400, "invalid_instructor");
        }

        var created = 0;
        var skippedExisting = 0;
        var skippedConflictOrInvalid = 0;

        for (var date = from; date <= request.ToDate; date = date.AddDays(1))
        {
            if (!days.Contains((int)date.DayOfWeek))
            {
                continue;
            }

            if (date.DayOfWeek == DayOfWeek.Sunday)
            {
                skippedConflictOrInvalid++;
                continue;
            }

            var exists = await _db.Set<PracticalLessonSession>()
                .AnyAsync(x => x.SchoolUserId == schoolUserId
                    && x.SessionDate == date
                    && x.StartTime == start
                    && x.InstructorUserId == request.InstructorUserId
                    && x.VehicleId == request.VehicleId
                    && x.Status != PracticalLessonStatuses.Cancelled, ct);
            if (exists)
            {
                skippedExisting++;
                continue;
            }

            try
            {
                await CreateLessonInternalAsync(
                    schoolUserId,
                    date,
                    start,
                    end,
                    request.InstructorUserId,
                    request.VehicleId,
                    capacity,
                    notes,
                    kind,
                    ct);
                created++;
            }
            catch (DomainException)
            {
                skippedConflictOrInvalid++;
            }
        }

        return new BulkCreatePracticalLessonsResult(created, skippedExisting, skippedConflictOrInvalid);
    }

    public async Task CancelLessonAsync(int schoolUserId, int lessonId, CancellationToken ct)
    {
        await _membership.EnsureActiveAsync(schoolUserId, ct);
        var session = await RequireLessonAsync(schoolUserId, lessonId, ct);
        session.Status = PracticalLessonStatuses.Cancelled;
        session.UpdatedAt = _clock.UtcNow;
        var reservations = await _db.Set<PracticalLessonReservation>()
            .Where(x => x.LessonSessionId == lessonId
                && PracticalReservationStatuses.ActiveStatuses.Contains(x.Status))
            .ToListAsync(ct);
        foreach (var r in reservations)
        {
            r.Status = PracticalReservationStatuses.CancelledBySchool;
            r.CancelledAt = _clock.UtcNow;
            r.UpdatedAt = _clock.UtcNow;
        }
        await _db.SaveChangesAsync(ct);
    }

    public async Task<PracticalStudentDashboardDto> GetStudentDashboardAsync(
        int studentUserId,
        CancellationToken ct)
    {
        var (schoolUserId, _) = await _theory.ResolveStudentSchoolPublicAsync(studentUserId, ct);
        var eligibility = await _theory.GetPracticalEligibilityAsync(schoolUserId, studentUserId, ct);

        try
        {
            return await BuildStudentDashboardAsync(schoolUserId, studentUserId, eligibility, ct);
        }
        catch
        {
            // Practical tables may be mid-migration on older Postgres DBs.
            return new PracticalStudentDashboardDto(
                eligibility,
                null,
                Array.Empty<PracticalLessonSessionDto>(),
                Array.Empty<PracticalLessonSessionDto>(),
                Array.Empty<PracticalInstructorOptionDto>());
        }
    }

    private async Task<PracticalStudentDashboardDto> BuildStudentDashboardAsync(
        int schoolUserId,
        int studentUserId,
        PracticalEligibilityDto eligibility,
        CancellationToken ct)
    {
        var nowUtc = _clock.UtcNow;
        var today = ColombiaTime.TodayInColombia();

        var myReservations = await _db.Set<PracticalLessonReservation>()
            .Include(x => x.LessonSession)!.ThenInclude(s => s!.Vehicle)
            .Where(x => x.StudentUserId == studentUserId
                && PracticalReservationStatuses.ActiveStatuses.Contains(x.Status))
            .ToListAsync(ct);

        var upcoming = myReservations
            .Where(r => r.LessonSession is not null)
            .Select(r => r.LessonSession!)
            .Where(s => s.Status == PracticalLessonStatuses.Scheduled
                && ColombiaTime.ToUtc(s.SessionDate, s.StartTime) >= nowUtc)
            .OrderBy(s => s.SessionDate)
            .ThenBy(s => s.StartTime)
            .ToList();

        PracticalLessonSessionDto? nextDto = null;
        if (upcoming.Count > 0)
        {
            nextDto = await MapLessonAsync(upcoming[0], studentUserId, includeAssignment: false, ct);
        }

        var upcomingDtos = new List<PracticalLessonSessionDto>();
        foreach (var s in upcoming.Take(8))
        {
            upcomingDtos.Add(await MapLessonAsync(s, studentUserId, includeAssignment: false, ct));
        }

        var available = await _db.Set<PracticalLessonSession>()
            .Include(x => x.Vehicle)
            .Where(x => x.SchoolUserId == schoolUserId
                && x.Status == PracticalLessonStatuses.Scheduled
                && x.SessionDate >= today)
            .OrderBy(x => x.SessionDate)
            .ThenBy(x => x.StartTime)
            .Take(90)
            .ToListAsync(ct);

        var availableDtos = new List<PracticalLessonSessionDto>();
        foreach (var s in available)
        {
            availableDtos.Add(await MapLessonAsync(s, studentUserId, includeAssignment: false, ct));
        }

        var enrollment = await _db.Set<SchoolStudentEnrollment>()
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.SchoolUserId == schoolUserId && x.StudentUserId == studentUserId,
                ct);
        var progress = await GetStudentLessonProgressAsync(
            schoolUserId,
            studentUserId,
            enrollment?.LicenseCategories,
            ct);
        var canBookExam = eligibility.CanBookPractical && progress.CanBookExam;

        availableDtos = availableDtos
            .Select(dto =>
            {
                if (!PracticalSessionKinds.IsExam(dto.Kind)
                    || dto.BookingState is not "can_reserve"
                    || canBookExam)
                {
                    return dto;
                }

                return dto with
                {
                    BookingState = "blocked",
                    BookingMessage = progress.ExamBlockReason
                        ?? "Aún no puedes agendar el examen de manejo."
                };
            })
            .ToList();

        var instructorOptions = availableDtos
            .Where(x => x.BookingState is "can_reserve" or "reserved")
            .GroupBy(x => x.InstructorUserId)
            .Select(g => new PracticalInstructorOptionDto(
                g.Key,
                g.First().InstructorName,
                g.Count(x => x.BookingState == "can_reserve")))
            .OrderBy(x => x.InstructorName)
            .ToList();

        return new PracticalStudentDashboardDto(
            eligibility,
            nextDto,
            upcomingDtos,
            availableDtos,
            instructorOptions,
            progress.Completed,
            progress.Required,
            progress.PracticeRequired,
            canBookExam,
            canBookExam ? null : progress.ExamBlockReason,
            progress.ExamScheduled,
            progress.ExamAttended);
    }

    public async Task<ApprenticePracticalSummaryDto> GetApprenticePracticalSummaryAsync(
        int schoolUserId,
        int studentUserId,
        CancellationToken ct)
    {
        var enrollment = await _db.Set<SchoolStudentEnrollment>()
            .FirstOrDefaultAsync(x => x.SchoolUserId == schoolUserId && x.StudentUserId == studentUserId, ct);
        var progress = await GetStudentLessonProgressAsync(
            schoolUserId,
            studentUserId,
            enrollment?.LicenseCategories,
            ct);

        var today = ColombiaTime.TodayInColombia();
        var reservations = await _db.Set<PracticalLessonReservation>()
            .Include(x => x.LessonSession)
            .Where(x => x.StudentUserId == studentUserId
                && x.LessonSession!.SchoolUserId == schoolUserId
                && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status))
            .ToListAsync(ct);

        var scheduled = reservations.Count(x =>
            x.Status == PracticalReservationStatuses.Reserved
            && x.LessonSession is not null
            && x.LessonSession.SessionDate >= today);

        var next = reservations
            .Where(x => x.Status == PracticalReservationStatuses.Reserved
                && x.LessonSession is not null
                && x.LessonSession.SessionDate >= today)
            .OrderBy(x => x.LessonSession!.SessionDate)
            .ThenBy(x => x.LessonSession!.StartTime)
            .FirstOrDefault();

        return new ApprenticePracticalSummaryDto(
            progress.Completed,
            progress.Required,
            scheduled,
            next?.LessonSession?.SessionDate.ToString("yyyy-MM-dd"),
            next?.LessonSession?.StartTime.ToString("HH:mm"));
    }

    public async Task<PracticalLessonSessionDto> ReserveAsync(
        int studentUserId,
        int lessonId,
        CancellationToken ct)
    {
        var (schoolUserId, _) = await _theory.ResolveStudentSchoolPublicAsync(studentUserId, ct);
        await _membership.EnsureActiveAsync(schoolUserId, ct);
        await _eligibility.EnsureStudentCanBookAsync(schoolUserId, studentUserId, ct);
        await _eligibility.EnsureNoBalanceDueAsync(schoolUserId, studentUserId, ct);

        var eligibility = await _theory.GetPracticalEligibilityAsync(schoolUserId, studentUserId, ct);
        if (!eligibility.CanBookPractical)
        {
            throw new DomainException(
                eligibility.BlockReason ?? "Aún no cumples los requisitos para clases de manejo.",
                400,
                "practical_not_eligible");
        }

        var session = await _db.Set<PracticalLessonSession>()
            .Include(x => x.Vehicle)
            .FirstOrDefaultAsync(x => x.Id == lessonId && x.SchoolUserId == schoolUserId, ct)
            ?? throw new NotFoundException("Clase no encontrada.", "lesson_not_found");

        if (session.Status != PracticalLessonStatuses.Scheduled)
        {
            throw new DomainException("Esta clase no está disponible.", 400, "lesson_unavailable");
        }

        if (PracticalSessionKinds.IsExam(session.Kind))
        {
            var enrollment = await _db.Set<SchoolStudentEnrollment>()
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.SchoolUserId == schoolUserId && x.StudentUserId == studentUserId,
                    ct);
            await EnsureStudentCanTakeExamAsync(
                schoolUserId,
                studentUserId,
                enrollment?.LicenseCategories,
                enrollment?.PracticalAuthorized == true,
                ct);
        }

        var studentConflict = await _db.Set<PracticalLessonReservation>()
            .Include(x => x.LessonSession)
            .AnyAsync(x => x.StudentUserId == studentUserId
                && x.LessonSession!.SchoolUserId == schoolUserId
                && x.LessonSession.SessionDate == session.SessionDate
                && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status), ct);
        if (studentConflict)
        {
            throw new DomainException(
                "Ya tienes una clase o examen de manejo programado ese día.",
                400,
                "student_day_taken");
        }

        var reserved = await _db.Set<PracticalLessonReservation>()
            .CountAsync(x => x.LessonSessionId == lessonId
                && PracticalReservationStatuses.ActiveStatuses.Contains(x.Status), ct);
        // Clase y examen: siempre 1 persona por cupo (aunque Capacity legado diga otra cosa).
        if (reserved >= PracticalScheduleLimits.SeatsPerSlot)
        {
            throw new DomainException(
                "Este horario ya tiene un estudiante. Solo se permite 1 persona por clase o examen de manejo.",
                400,
                "lesson_full");
        }

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        if (_db.Database.IsNpgsql())
        {
            await _db.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock(@p0)",
                new object[] { lessonId },
                ct);
        }

        var reservedUnderLock = await _db.Set<PracticalLessonReservation>()
            .CountAsync(x => x.LessonSessionId == lessonId
                && PracticalReservationStatuses.ActiveStatuses.Contains(x.Status), ct);
        if (reservedUnderLock >= PracticalScheduleLimits.SeatsPerSlot)
        {
            throw new DomainException(
                "Este horario ya tiene un estudiante. Solo se permite 1 persona por clase o examen de manejo.",
                400,
                "lesson_full");
        }

        var existing = await _db.Set<PracticalLessonReservation>()
            .FirstOrDefaultAsync(x => x.LessonSessionId == lessonId
                && x.StudentUserId == studentUserId
                && PracticalReservationStatuses.ActiveStatuses.Contains(x.Status), ct);
        if (existing is not null)
        {
            await tx.CommitAsync(ct);
            return await MapLessonAsync(session, studentUserId, includeAssignment: false, ct);
        }

        var now = _clock.UtcNow;
        await _db.Set<PracticalLessonReservation>().AddAsync(new PracticalLessonReservation
        {
            LessonSessionId = lessonId,
            StudentUserId = studentUserId,
            Status = PracticalReservationStatuses.Reserved,
            ReservedAt = now,
            CreatedAt = now,
            UpdatedAt = now
        }, ct);
        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var kindLabel = PracticalSessionKinds.IsExam(session.Kind) ? "examen de manejo" : "clase de manejo";
        await _notifications.NotifyUserAsync(
            studentUserId,
            "Cupo de manejo reservado",
            $"Reservaste tu {kindLabel} del {session.SessionDate:dd/MM/yyyy} a las {session.StartTime:HH:mm}. Abre Mi formación o Clases de manejo.",
            NotificationTypes.TheoryClass,
            null,
            "practical_reservation",
            lessonId,
            ct);

        return await MapLessonAsync(session, studentUserId, includeAssignment: false, ct);
    }

    public async Task CancelReservationAsync(int studentUserId, int reservationId, CancellationToken ct)
    {
        var reservation = await _db.Set<PracticalLessonReservation>()
            .Include(x => x.LessonSession)
            .FirstOrDefaultAsync(x => x.Id == reservationId && x.StudentUserId == studentUserId, ct)
            ?? throw new NotFoundException("Reserva no encontrada.", "reservation_not_found");

        if (!PracticalReservationStatuses.ActiveStatuses.Contains(reservation.Status))
        {
            return;
        }

        var session = reservation.LessonSession
            ?? throw new NotFoundException("Clase no encontrada.", "lesson_not_found");
        var settings = await _db.Set<TheoryTrainingSettings>()
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.SchoolUserId == session.SchoolUserId, ct);
        var minCancelHours = settings?.MinCancelHours ?? 2;
        if (minCancelHours > 0)
        {
            var startUtc = ColombiaTime.ToUtc(session.SessionDate, session.StartTime);
            if (_clock.UtcNow > startUtc.AddHours(-minCancelHours))
            {
                throw new DomainException(
                    $"No puedes cancelar esta clase con menos de {minCancelHours} hora(s) de anticipación.",
                    400,
                    "cancel_too_late");
            }
        }

        reservation.Status = PracticalReservationStatuses.CancelledByStudent;
        reservation.CancelledAt = _clock.UtcNow;
        reservation.UpdatedAt = _clock.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _notifications.NotifyUserAsync(
            studentUserId,
            "Reserva de manejo cancelada",
            $"Cancelaste el cupo del {session.SessionDate:dd/MM/yyyy} a las {session.StartTime:HH:mm}.",
            NotificationTypes.TheoryClass,
            null,
            "practical_cancel",
            reservation.Id,
            ct);

        await OfferNextPracticalWaitlistAsync(session.SchoolUserId, session.Id, session, ct);
    }

    /// <summary>
    /// Moves an active practical reservation to another lesson atomically.
    /// If the new seat cannot be taken, the original reservation stays active.
    /// </summary>
    public async Task<PracticalLessonSessionDto> RescheduleReservationAsync(
        int studentUserId,
        int reservationId,
        int newLessonId,
        CancellationToken ct)
    {
        var oldReservation = await _db.Set<PracticalLessonReservation>()
            .Include(x => x.LessonSession)
            .FirstOrDefaultAsync(x => x.Id == reservationId && x.StudentUserId == studentUserId, ct)
            ?? throw new NotFoundException("Reserva no encontrada.", "reservation_not_found");

        if (!PracticalReservationStatuses.ActiveStatuses.Contains(oldReservation.Status))
        {
            throw new DomainException("Esta reserva ya no está activa.", 400, "reservation_inactive");
        }

        var oldSession = oldReservation.LessonSession
            ?? throw new NotFoundException("Clase no encontrada.", "lesson_not_found");
        if (oldSession.Id == newLessonId)
        {
            throw new DomainException("Elige un horario distinto al actual.", 400, "same_lesson");
        }

        var (schoolUserId, _) = await _theory.ResolveStudentSchoolPublicAsync(studentUserId, ct);
        if (oldSession.SchoolUserId != schoolUserId)
        {
            throw new ForbiddenException("Esta reserva no pertenece a tu escuela.", "school_mismatch");
        }

        var settings = await _db.Set<TheoryTrainingSettings>()
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.SchoolUserId == schoolUserId, ct);
        var minCancelHours = settings?.MinCancelHours ?? 2;
        if (minCancelHours > 0)
        {
            var startUtc = ColombiaTime.ToUtc(oldSession.SessionDate, oldSession.StartTime);
            if (_clock.UtcNow > startUtc.AddHours(-minCancelHours))
            {
                throw new DomainException(
                    $"No puedes reprogramar esta clase con menos de {minCancelHours} hora(s) de anticipación.",
                    400,
                    "cancel_too_late");
            }
        }

        await _membership.EnsureActiveAsync(schoolUserId, ct);
        await _eligibility.EnsureStudentCanBookAsync(schoolUserId, studentUserId, ct);
        await _eligibility.EnsureNoBalanceDueAsync(schoolUserId, studentUserId, ct);

        var pe = await _theory.GetPracticalEligibilityAsync(schoolUserId, studentUserId, ct);
        if (!pe.CanBookPractical)
        {
            throw new DomainException(
                pe.BlockReason ?? "Aún no cumples los requisitos para clases de manejo.",
                400,
                "practical_not_eligible");
        }

        var newSession = await _db.Set<PracticalLessonSession>()
            .Include(x => x.Vehicle)
            .FirstOrDefaultAsync(x => x.Id == newLessonId && x.SchoolUserId == schoolUserId, ct)
            ?? throw new NotFoundException("Clase no encontrada.", "lesson_not_found");

        if (newSession.Status != PracticalLessonStatuses.Scheduled)
        {
            throw new DomainException("Esta clase no está disponible.", 400, "lesson_unavailable");
        }

        if (PracticalSessionKinds.IsExam(newSession.Kind))
        {
            var enrollment = await _db.Set<SchoolStudentEnrollment>()
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.SchoolUserId == schoolUserId && x.StudentUserId == studentUserId,
                    ct);
            await EnsureStudentCanTakeExamAsync(
                schoolUserId,
                studentUserId,
                enrollment?.LicenseCategories,
                enrollment?.PracticalAuthorized == true,
                ct);
        }

        if (oldSession.SessionDate != newSession.SessionDate)
        {
            var studentConflict = await _db.Set<PracticalLessonReservation>()
                .Include(x => x.LessonSession)
                .AnyAsync(x => x.StudentUserId == studentUserId
                    && x.Id != reservationId
                    && x.LessonSession!.SchoolUserId == schoolUserId
                    && x.LessonSession.SessionDate == newSession.SessionDate
                    && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status), ct);
            if (studentConflict)
            {
                throw new DomainException(
                    "Ya tienes una clase o examen de manejo programado ese día.",
                    400,
                    "student_day_taken");
            }
        }

        var firstLock = Math.Min(oldSession.Id, newLessonId);
        var secondLock = Math.Max(oldSession.Id, newLessonId);

        await using var tx = await _db.Database.BeginTransactionAsync(ct);
        if (_db.Database.IsNpgsql())
        {
            await _db.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_xact_lock(@p0)",
                new object[] { firstLock },
                ct);
            if (secondLock != firstLock)
            {
                await _db.Database.ExecuteSqlRawAsync(
                    "SELECT pg_advisory_xact_lock(@p0)",
                    new object[] { secondLock },
                    ct);
            }
        }

        var reservedUnderLock = await _db.Set<PracticalLessonReservation>()
            .CountAsync(x => x.LessonSessionId == newLessonId
                && PracticalReservationStatuses.ActiveStatuses.Contains(x.Status), ct);
        if (reservedUnderLock >= PracticalScheduleLimits.SeatsPerSlot)
        {
            throw new DomainException(
                "El nuevo horario ya no tiene cupo. Tu reserva original se mantiene.",
                409,
                "lesson_full");
        }

        var now = _clock.UtcNow;
        await _db.Set<PracticalLessonReservation>().AddAsync(new PracticalLessonReservation
        {
            LessonSessionId = newLessonId,
            StudentUserId = studentUserId,
            Status = PracticalReservationStatuses.Reserved,
            ReservedAt = now,
            CreatedAt = now,
            UpdatedAt = now
        }, ct);

        oldReservation.Status = PracticalReservationStatuses.Rescheduled;
        oldReservation.CancelledAt = now;
        oldReservation.UpdatedAt = now;

        await _db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        var kindLabel = PracticalSessionKinds.IsExam(newSession.Kind) ? "examen de manejo" : "clase de manejo";
        await _notifications.NotifyUserAsync(
            studentUserId,
            "Manejo reprogramado",
            $"Moviste tu {kindLabel} al {newSession.SessionDate:dd/MM/yyyy} a las {newSession.StartTime:HH:mm}.",
            NotificationTypes.TheoryClass,
            null,
            "practical_reschedule",
            newLessonId,
            ct);

        await OfferNextPracticalWaitlistAsync(schoolUserId, oldSession.Id, oldSession, ct);

        return await MapLessonAsync(newSession, studentUserId, includeAssignment: false, ct);
    }

    public async Task<ScheduleWaitlistEntryDto> JoinPracticalWaitlistAsync(
        int studentUserId,
        int lessonId,
        CancellationToken ct)
    {
        var (schoolUserId, _) = await _theory.ResolveStudentSchoolPublicAsync(studentUserId, ct);
        await _membership.EnsureActiveAsync(schoolUserId, ct);
        await _eligibility.EnsureStudentCanBookAsync(schoolUserId, studentUserId, ct);
        await _eligibility.EnsureNoBalanceDueAsync(schoolUserId, studentUserId, ct);

        var pe = await _theory.GetPracticalEligibilityAsync(schoolUserId, studentUserId, ct);
        if (!pe.CanBookPractical)
        {
            throw new DomainException(
                pe.BlockReason ?? "Aún no cumples los requisitos para clases de manejo.",
                400,
                "practical_not_eligible");
        }

        var session = await _db.Set<PracticalLessonSession>()
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == lessonId && x.SchoolUserId == schoolUserId, ct)
            ?? throw new NotFoundException("Clase no encontrada.", "lesson_not_found");

        if (session.Status != PracticalLessonStatuses.Scheduled)
        {
            throw new DomainException("Esta clase no está disponible.", 400, "lesson_unavailable");
        }

        var reserved = await _db.Set<PracticalLessonReservation>()
            .CountAsync(x => x.LessonSessionId == lessonId
                && PracticalReservationStatuses.ActiveStatuses.Contains(x.Status), ct);
        if (reserved < PracticalScheduleLimits.SeatsPerSlot)
        {
            throw new DomainException(
                "Todavía hay cupo en este horario. Resérvalo directamente.",
                400,
                "lesson_has_seats");
        }

        var existingQueue = await _db.Set<ScheduleWaitlistEntry>()
            .FirstOrDefaultAsync(x => x.Kind == ScheduleWaitlistKinds.PracticalLesson
                && x.TargetId == lessonId
                && x.StudentUserId == studentUserId
                && ScheduleWaitlistStatuses.QueueStatuses.Contains(x.Status), ct);
        if (existingQueue is not null)
        {
            return MapPracticalWaitlist(existingQueue, session);
        }

        var maxPos = await _db.Set<ScheduleWaitlistEntry>()
            .Where(x => x.Kind == ScheduleWaitlistKinds.PracticalLesson
                && x.TargetId == lessonId
                && ScheduleWaitlistStatuses.QueueStatuses.Contains(x.Status))
            .Select(x => (int?)x.Position)
            .MaxAsync(ct) ?? 0;

        var now = _clock.UtcNow;
        var entry = new ScheduleWaitlistEntry
        {
            SchoolUserId = schoolUserId,
            Kind = ScheduleWaitlistKinds.PracticalLesson,
            TargetId = lessonId,
            StudentUserId = studentUserId,
            Position = maxPos + 1,
            Status = ScheduleWaitlistStatuses.Waiting,
            CreatedAt = now,
            UpdatedAt = now
        };
        await _db.Set<ScheduleWaitlistEntry>().AddAsync(entry, ct);
        await _db.SaveChangesAsync(ct);
        return MapPracticalWaitlist(entry, session);
    }

    public async Task<PracticalLessonSessionDto> ConfirmPracticalWaitlistOfferAsync(
        int studentUserId,
        int waitlistId,
        CancellationToken ct)
    {
        var entry = await _db.Set<ScheduleWaitlistEntry>()
            .FirstOrDefaultAsync(x => x.Id == waitlistId
                && x.StudentUserId == studentUserId
                && x.Kind == ScheduleWaitlistKinds.PracticalLesson, ct)
            ?? throw new NotFoundException("Oferta no encontrada.", "waitlist_not_found");

        if (entry.Status != ScheduleWaitlistStatuses.Offered)
        {
            throw new DomainException("No hay una oferta activa para confirmar.", 400, "waitlist_not_offered");
        }

        if (entry.OfferExpiresAt is { } exp && _clock.UtcNow > exp)
        {
            entry.Status = ScheduleWaitlistStatuses.Expired;
            entry.UpdatedAt = _clock.UtcNow;
            await _db.SaveChangesAsync(ct);
            var session = await _db.Set<PracticalLessonSession>()
                .FirstOrDefaultAsync(x => x.Id == entry.TargetId, ct);
            if (session is not null)
            {
                await OfferNextPracticalWaitlistAsync(entry.SchoolUserId, entry.TargetId, session, ct);
            }

            throw new DomainException(
                "La oferta expiró. Si aún hay cupo, el siguiente en la lista será notificado.",
                400,
                "waitlist_offer_expired");
        }

        try
        {
            var dto = await ReserveAsync(studentUserId, entry.TargetId, ct);
            entry.Status = ScheduleWaitlistStatuses.Confirmed;
            entry.UpdatedAt = _clock.UtcNow;
            await _db.SaveChangesAsync(ct);
            return dto;
        }
        catch (DomainException)
        {
            entry.Status = ScheduleWaitlistStatuses.Expired;
            entry.UpdatedAt = _clock.UtcNow;
            await _db.SaveChangesAsync(ct);
            var session = await _db.Set<PracticalLessonSession>()
                .FirstOrDefaultAsync(x => x.Id == entry.TargetId, ct);
            if (session is not null)
            {
                await OfferNextPracticalWaitlistAsync(entry.SchoolUserId, entry.TargetId, session, ct);
            }

            throw;
        }
    }

    private async Task OfferNextPracticalWaitlistAsync(
        int schoolUserId,
        int lessonId,
        PracticalLessonSession session,
        CancellationToken ct)
    {
        try
        {
            var now = _clock.UtcNow;
            var stale = await _db.Set<ScheduleWaitlistEntry>()
                .Where(x => x.Kind == ScheduleWaitlistKinds.PracticalLesson
                    && x.TargetId == lessonId
                    && x.Status == ScheduleWaitlistStatuses.Offered
                    && x.OfferExpiresAt != null
                    && x.OfferExpiresAt < now)
                .ToListAsync(ct);
            foreach (var s in stale)
            {
                s.Status = ScheduleWaitlistStatuses.Expired;
                s.UpdatedAt = now;
            }

            var reserved = await _db.Set<PracticalLessonReservation>()
                .CountAsync(x => x.LessonSessionId == lessonId
                    && PracticalReservationStatuses.ActiveStatuses.Contains(x.Status), ct);
            if (reserved >= PracticalScheduleLimits.SeatsPerSlot)
            {
                if (stale.Count > 0)
                {
                    await _db.SaveChangesAsync(ct);
                }

                return;
            }

            var hasOpenOffer = await _db.Set<ScheduleWaitlistEntry>()
                .AnyAsync(x => x.Kind == ScheduleWaitlistKinds.PracticalLesson
                    && x.TargetId == lessonId
                    && x.Status == ScheduleWaitlistStatuses.Offered
                    && (x.OfferExpiresAt == null || x.OfferExpiresAt >= now), ct);
            if (hasOpenOffer)
            {
                if (stale.Count > 0)
                {
                    await _db.SaveChangesAsync(ct);
                }

                return;
            }

            var next = await _db.Set<ScheduleWaitlistEntry>()
                .Where(x => x.Kind == ScheduleWaitlistKinds.PracticalLesson
                    && x.TargetId == lessonId
                    && x.Status == ScheduleWaitlistStatuses.Waiting)
                .OrderBy(x => x.Position)
                .ThenBy(x => x.Id)
                .FirstOrDefaultAsync(ct);
            if (next is null)
            {
                if (stale.Count > 0)
                {
                    await _db.SaveChangesAsync(ct);
                }

                return;
            }

            next.Status = ScheduleWaitlistStatuses.Offered;
            next.OfferedAt = now;
            next.OfferExpiresAt = now.Add(TimeSpan.FromHours(2));
            next.UpdatedAt = now;
            await _db.SaveChangesAsync(ct);

            var kindLabel = PracticalSessionKinds.IsExam(session.Kind) ? "examen de manejo" : "clase de manejo";
            await _notifications.NotifyUsersAsync(
                [next.StudentUserId],
                new NotificationDraft(
                    $"Cupo liberado: {kindLabel}",
                    $"Hay un cupo el {session.SessionDate:dd/MM/yyyy} a las {session.StartTime:HH:mm}. Confirma en Mi formación en las próximas 2 horas.",
                    NotificationTypes.Reminder,
                    RelatedEntity: "practical_waitlist_offer",
                    RelatedId: next.Id,
                    Link: "/student/formacion",
                    Priority: NotificationPriorities.High,
                    DedupeKey: $"practical-waitlist-offer:{next.Id}"),
                ct);
        }
        catch
        {
            /* best effort */
        }
    }

    private static ScheduleWaitlistEntryDto MapPracticalWaitlist(
        ScheduleWaitlistEntry entry,
        PracticalLessonSession session) =>
        new(
            entry.Id,
            entry.Kind,
            entry.TargetId,
            entry.Position,
            entry.Status,
            entry.OfferedAt?.ToString("O"),
            entry.OfferExpiresAt?.ToString("O"),
            session.SessionDate.ToString("yyyy-MM-dd"),
            session.StartTime.ToString("HH:mm"));

    public async Task<IReadOnlyList<PracticalLessonSessionDto>> ListAttendanceLessonsAsync(
        int schoolUserId,
        CancellationToken ct)
    {
        var today = ColombiaTime.TodayInColombia();
        var from = today.AddDays(-7);
        var to = today.AddDays(14);
        var lessonIds = await _db.Set<PracticalLessonReservation>()
            .Where(r => PracticalReservationStatuses.OccupiesSeatStatuses.Contains(r.Status))
            .Select(r => r.LessonSessionId)
            .Distinct()
            .ToListAsync(ct);

        var sessions = await _db.Set<PracticalLessonSession>()
            .Include(x => x.Vehicle)
            .Where(x => x.SchoolUserId == schoolUserId
                && lessonIds.Contains(x.Id)
                && x.SessionDate >= from
                && x.SessionDate <= to
                && x.Status == PracticalLessonStatuses.Scheduled)
            .OrderBy(x => x.SessionDate)
            .ThenBy(x => x.StartTime)
            .ToListAsync(ct);

        var result = new List<PracticalLessonSessionDto>();
        foreach (var s in sessions)
        {
            result.Add(await MapLessonAsync(s, null, includeAssignment: true, ct));
        }

        return result;
    }

    public async Task<IReadOnlyList<PracticalAttendanceRowDto>> ListAttendanceAsync(
        int schoolUserId,
        int lessonId,
        CancellationToken ct)
    {
        await RequireLessonAsync(schoolUserId, lessonId, ct);
        var reservations = await _db.Set<PracticalLessonReservation>()
            .Where(x => x.LessonSessionId == lessonId
                && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status))
            .ToListAsync(ct);

        var rows = new List<PracticalAttendanceRowDto>();
        foreach (var r in reservations)
        {
            var user = await _users.GetByIdAsync(r.StudentUserId, ct);
            var status = r.Status switch
            {
                PracticalReservationStatuses.Attended => TheoryAttendanceStatuses.Present,
                PracticalReservationStatuses.NoShow => TheoryAttendanceStatuses.Absent,
                _ => TheoryAttendanceStatuses.Pending
            };
            rows.Add(new PracticalAttendanceRowDto(
                r.StudentUserId,
                user?.Name ?? $"Estudiante {r.StudentUserId}",
                status,
                r.Id));
        }

        return rows.OrderBy(x => x.StudentName).ToList();
    }

    public async Task MarkAttendanceAsync(
        int schoolUserId,
        int lessonId,
        MarkAttendanceRequest request,
        CancellationToken ct)
    {
        await _membership.EnsureActiveAsync(schoolUserId, ct);
        await RequireLessonAsync(schoolUserId, lessonId, ct);
        var reservation = await _db.Set<PracticalLessonReservation>()
            .FirstOrDefaultAsync(x => x.LessonSessionId == lessonId
                && x.StudentUserId == request.StudentUserId
                && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status), ct)
            ?? throw new NotFoundException("Reserva no encontrada.", "reservation_not_found");

        var now = _clock.UtcNow;
        reservation.Status = request.Status switch
        {
            TheoryAttendanceStatuses.Present or TheoryAttendanceStatuses.Late
                => PracticalReservationStatuses.Attended,
            TheoryAttendanceStatuses.Absent => PracticalReservationStatuses.NoShow,
            _ => PracticalReservationStatuses.Reserved
        };
        reservation.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
    }

    public async Task MarkAttendanceBatchAsync(
        int schoolUserId,
        int lessonId,
        MarkAttendanceBatchRequest request,
        CancellationToken ct)
    {
        foreach (var row in request.Rows)
        {
            await MarkAttendanceAsync(schoolUserId, lessonId, row, ct);
        }
    }

    private async Task<PracticalLessonSession> RequireLessonAsync(
        int schoolUserId,
        int lessonId,
        CancellationToken ct) =>
        await _db.Set<PracticalLessonSession>()
            .FirstOrDefaultAsync(x => x.Id == lessonId && x.SchoolUserId == schoolUserId, ct)
            ?? throw new NotFoundException("Clase no encontrada.", "lesson_not_found");

    private static void EnsureExamDuration(string kind, TimeOnly start, TimeOnly end)
    {
        if (!PracticalSessionKinds.IsExam(kind))
        {
            return;
        }

        if (GetLessonDurationHours(start, end) != 1m)
        {
            throw new DomainException(
                "El examen de manejo solo se agenda de 1 hora.",
                400,
                "exam_duration_one_hour");
        }
    }

    private async Task<PracticalLessonSession> CreateLessonInternalAsync(
        int schoolUserId,
        DateOnly sessionDate,
        TimeOnly start,
        TimeOnly end,
        int instructorUserId,
        int vehicleId,
        int capacity,
        string? notes,
        string kind,
        CancellationToken ct)
    {
        var vehicle = await _db.Set<PracticalVehicle>()
            .FirstOrDefaultAsync(x => x.Id == vehicleId && x.SchoolUserId == schoolUserId && x.IsActive, ct)
            ?? throw new DomainException("Vehículo no válido.", 400, "invalid_vehicle");

        var instructor = await _users.GetByIdAsync(instructorUserId, ct)
            ?? throw new DomainException("Instructor no válido.", 400, "invalid_instructor");
        if (instructor.SchoolId != schoolUserId || instructor.Role != Roles.Teacher)
        {
            throw new DomainException("El instructor no pertenece a la escuela.", 400, "invalid_instructor");
        }

        var normalizedKind = PracticalSessionKinds.Normalize(kind);
        EnsureExamDuration(normalizedKind, start, end);

        await EnsureNoScheduleConflictAsync(
            schoolUserId,
            sessionDate,
            start,
            end,
            instructorUserId,
            vehicleId,
            excludeLessonId: null,
            ct);

        await EnsureInstructorDailyHourLimitAsync(
            schoolUserId,
            sessionDate,
            start,
            end,
            instructorUserId,
            excludeLessonId: null,
            ct);

        var now = _clock.UtcNow;
        var session = new PracticalLessonSession
        {
            SchoolUserId = schoolUserId,
            SessionDate = sessionDate,
            StartTime = start,
            EndTime = end,
            InstructorUserId = instructorUserId,
            VehicleId = vehicle.Id,
            Capacity = PracticalScheduleLimits.SeatsPerSlot,
            Kind = normalizedKind,
            Notes = notes,
            Status = PracticalLessonStatuses.Scheduled,
            CreatedAt = now,
            UpdatedAt = now,
            Vehicle = vehicle
        };
        await _db.Set<PracticalLessonSession>().AddAsync(session, ct);
        await _db.SaveChangesAsync(ct);
        return session;
    }

    private async Task EnsureNoScheduleConflictAsync(
        int schoolUserId,
        DateOnly sessionDate,
        TimeOnly start,
        TimeOnly end,
        int instructorUserId,
        int vehicleId,
        int? excludeLessonId,
        CancellationToken ct)
    {
        var query = _db.Set<PracticalLessonSession>()
            .Where(x => x.SchoolUserId == schoolUserId
                && x.SessionDate == sessionDate
                && x.Status != PracticalLessonStatuses.Cancelled
                && x.StartTime < end
                && x.EndTime > start
                && (x.InstructorUserId == instructorUserId || x.VehicleId == vehicleId));

        if (excludeLessonId is > 0)
        {
            query = query.Where(x => x.Id != excludeLessonId);
        }

        if (await query.AnyAsync(ct))
        {
            throw new DomainException(
                "El instructor o el vehículo ya tienen una clase en ese horario.",
                400,
                "schedule_conflict");
        }
    }

    private async Task EnsureInstructorDailyHourLimitAsync(
        int schoolUserId,
        DateOnly sessionDate,
        TimeOnly start,
        TimeOnly end,
        int instructorUserId,
        int? excludeLessonId,
        CancellationToken ct)
    {
        var query = _db.Set<PracticalLessonSession>()
            .Where(x => x.SchoolUserId == schoolUserId
                && x.SessionDate == sessionDate
                && x.InstructorUserId == instructorUserId
                && x.Status != PracticalLessonStatuses.Cancelled);

        if (excludeLessonId is > 0)
        {
            query = query.Where(x => x.Id != excludeLessonId);
        }

        var sessions = await query.ToListAsync(ct);
        var used = sessions.Sum(s => GetLessonDurationHours(s.StartTime, s.EndTime));
        var adding = GetLessonDurationHours(start, end);

        if (used + adding > PracticalScheduleLimits.MaxDailyInstructorHours)
        {
            throw new DomainException(
                $"El instructor ya tiene {used:0.#} h programadas ese día. Máximo {PracticalScheduleLimits.MaxDailyInstructorHours} horas por día.",
                400,
                "daily_hour_limit");
        }
    }

    private static decimal GetLessonDurationHours(TimeOnly start, TimeOnly end)
    {
        var minutes = (end - start).TotalMinutes;
        if (minutes < 0)
        {
            return 0;
        }

        if (end.Minute == 59)
        {
            minutes += 1;
        }

        return (decimal)(minutes / 60.0);
    }

    private sealed record PracticalProgress(
        int Completed,
        int Required,
        int PracticeRequired,
        int NextNumber,
        bool CanBookExam,
        bool ExamScheduled,
        bool ExamAttended,
        string? ExamBlockReason);

    private async Task<PracticalProgress> GetStudentLessonProgressAsync(
        int schoolUserId,
        int studentUserId,
        string? licenseCategories,
        CancellationToken ct)
    {
        var required = PracticalLessonRequirements.GetRequired(licenseCategories);
        var practiceRequired = PracticalLessonRequirements.GetPracticeRequired(licenseCategories);

        // Compare Kind to the constant — IsExam() is not EF-translatable inside IQueryable.
        var practiceReservations = await _db.Set<PracticalLessonReservation>()
            .Include(x => x.LessonSession)
            .Where(x => x.StudentUserId == studentUserId
                && x.LessonSession!.SchoolUserId == schoolUserId
                && x.LessonSession.Kind != PracticalSessionKinds.Exam
                && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status))
            .OrderBy(x => x.LessonSession!.SessionDate)
            .ThenBy(x => x.LessonSession!.StartTime)
            .ToListAsync(ct);

        var completed = practiceReservations.Count(x => x.Status == PracticalReservationStatuses.Attended);
        var nextNumber = Math.Min(practiceRequired, Math.Max(completed + 1, 1));

        var examReservations = await _db.Set<PracticalLessonReservation>()
            .Include(x => x.LessonSession)
            .Where(x => x.StudentUserId == studentUserId
                && x.LessonSession!.SchoolUserId == schoolUserId
                && x.LessonSession.Kind == PracticalSessionKinds.Exam
                && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status))
            .ToListAsync(ct);

        var examAttended = examReservations.Any(x => x.Status == PracticalReservationStatuses.Attended);
        var today = ColombiaTime.TodayInColombia();
        var examScheduled = examReservations.Any(x =>
            x.Status == PracticalReservationStatuses.Reserved
            && x.LessonSession is not null
            && x.LessonSession.SessionDate >= today);

        string? examBlock = null;
        var canBookExam = false;
        if (completed < practiceRequired)
        {
            examBlock =
                $"Debes completar {practiceRequired} clases de manejo antes del examen (vas {completed}/{practiceRequired}). La última hora del programa es el examen.";
        }
        else if (examAttended)
        {
            examBlock = "Ya presentaste el examen de manejo.";
        }
        else if (examScheduled)
        {
            examBlock = "Ya tienes un examen de manejo agendado.";
            canBookExam = false;
        }
        else
        {
            canBookExam = true;
        }

        return new PracticalProgress(
            completed,
            required,
            practiceRequired,
            nextNumber,
            canBookExam,
            examScheduled,
            examAttended,
            examBlock);
    }

    private async Task EnsureStudentCanTakeExamAsync(
        int schoolUserId,
        int studentUserId,
        string? licenseCategories,
        bool practicalAuthorized,
        CancellationToken ct)
    {
        if (!practicalAuthorized)
        {
            throw new DomainException(
                "El estudiante no está autorizado para clases de manejo.",
                400,
                "practical_not_authorized");
        }

        var progress = await GetStudentLessonProgressAsync(
            schoolUserId,
            studentUserId,
            licenseCategories,
            ct);
        if (!progress.CanBookExam)
        {
            throw new DomainException(
                progress.ExamBlockReason
                    ?? "Aún no puedes agendar el examen de manejo.",
                400,
                "practical_exam_not_eligible");
        }
    }

    private async Task<PracticalLessonAssignmentDto?> BuildAssignmentAsync(
        int schoolUserId,
        int lessonId,
        CancellationToken ct)
    {
        var reservation = await _db.Set<PracticalLessonReservation>()
            .Include(x => x.LessonSession)
            .FirstOrDefaultAsync(x => x.LessonSessionId == lessonId
                && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status), ct);
        if (reservation is null)
        {
            return null;
        }

        var enrollment = await _db.Set<SchoolStudentEnrollment>()
            .FirstOrDefaultAsync(x => x.SchoolUserId == schoolUserId
                && x.StudentUserId == reservation.StudentUserId, ct);
        var user = await _users.GetByIdAsync(reservation.StudentUserId, ct);
        var progress = await GetStudentLessonProgressAsync(
            schoolUserId,
            reservation.StudentUserId,
            enrollment?.LicenseCategories,
            ct);

        var ordered = await _db.Set<PracticalLessonReservation>()
            .Include(x => x.LessonSession)
            .Where(x => x.StudentUserId == reservation.StudentUserId
                && x.LessonSession!.SchoolUserId == schoolUserId
                && x.LessonSession.Kind != PracticalSessionKinds.Exam
                && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status))
            .OrderBy(x => x.LessonSession!.SessionDate)
            .ThenBy(x => x.LessonSession!.StartTime)
            .Select(x => x.Id)
            .ToListAsync(ct);

        var lessonNumber = ordered.IndexOf(reservation.Id) + 1;
        if (lessonNumber <= 0)
        {
            lessonNumber = PracticalSessionKinds.IsExam(reservation.LessonSession?.Kind)
                ? 0
                : progress.NextNumber;
        }

        return new PracticalLessonAssignmentDto(
            reservation.StudentUserId,
            user?.Name ?? $"Estudiante {reservation.StudentUserId}",
            PracticalLessonRequirements.PrimaryCategory(enrollment?.LicenseCategories),
            lessonNumber,
            progress.PracticeRequired,
            reservation.Id,
            reservation.Status);
    }

    private async Task<PracticalLessonSessionDto> MapLessonAsync(
        PracticalLessonSession session,
        int? studentUserId,
        bool includeAssignment,
        CancellationToken ct)
    {
        var instructor = await _users.GetByIdAsync(session.InstructorUserId, ct);
        var reserved = await _db.Set<PracticalLessonReservation>()
            .CountAsync(x => x.LessonSessionId == session.Id
                && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status), ct);
        var activeReserved = await _db.Set<PracticalLessonReservation>()
            .CountAsync(x => x.LessonSessionId == session.Id
                && PracticalReservationStatuses.ActiveStatuses.Contains(x.Status), ct);

        int? myReservationId = null;
        string? bookingState = null;
        string? bookingMessage = null;
        PracticalLessonAssignmentDto? assignment = null;

        if (includeAssignment)
        {
            assignment = await BuildAssignmentAsync(session.SchoolUserId, session.Id, ct);
        }

        if (studentUserId is int sid)
        {
            var mine = await _db.Set<PracticalLessonReservation>()
                .FirstOrDefaultAsync(x => x.LessonSessionId == session.Id
                    && x.StudentUserId == sid
                    && PracticalReservationStatuses.OccupiesSeatStatuses.Contains(x.Status), ct);
            if (mine is not null)
            {
                myReservationId = mine.Id;
                bookingState = mine.Status == PracticalReservationStatuses.Reserved
                    ? "reserved"
                    : "attended";
                bookingMessage = mine.Status switch
                {
                    PracticalReservationStatuses.Reserved => "Reservada",
                    PracticalReservationStatuses.Attended => "Asistió",
                    PracticalReservationStatuses.NoShow => "No asistió",
                    _ => mine.Status
                };
            }
            else if (activeReserved >= session.Capacity)
            {
                bookingState = "full";
                bookingMessage = "Sin cupos";
            }
            else
            {
                bookingState = "can_reserve";
                bookingMessage = session.Capacity - activeReserved > 0 ? "1 cupo" : "Sin cupos";
            }
        }

        return new PracticalLessonSessionDto(
            session.Id,
            session.SessionDate.ToString("yyyy-MM-dd"),
            session.StartTime.ToString("HH:mm"),
            session.EndTime.ToString("HH:mm"),
            session.InstructorUserId,
            instructor?.Name ?? "Instructor",
            session.VehicleId,
            session.Vehicle?.Label ?? "Vehículo",
            session.Capacity,
            reserved,
            Math.Max(0, session.Capacity - activeReserved),
            session.Status,
            session.Notes,
            bookingState,
            bookingMessage,
            myReservationId,
            assignment,
            PracticalSessionKinds.Normalize(session.Kind));
    }

    private static DateOnly StartOfWeek(DateOnly date)
    {
        var diff = ((int)date.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        return date.AddDays(-diff);
    }

    private static TimeOnly ParseTime(string value)
    {
        if (TimeOnly.TryParse(value.Trim(), System.Globalization.CultureInfo.InvariantCulture, out var time))
        {
            return time;
        }

        throw new DomainException("La hora no es válida.", 400, "invalid_time");
    }
}
