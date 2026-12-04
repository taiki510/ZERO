using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Reception;

/// <summary>
/// 受付のモジュールの表（reception スキーマ。docs/specs/visit-flow.md 5.1節）。どの表も医療機関で分ける（行単位のセキュリティは移行の SQL で付ける）。
/// 移行の SQL で足すもの（EF のモデルには出ない）：行単位のセキュリティ、権限、encounter_state の守る列のトリガー
/// （tenant_id・encounter_id の書き換えを所有者のトリガーで拒む。SQLSTATE <see cref="ReceptionModule.GuardTriggerSqlState"/>）。
/// 追記だけの表（encounter・encounter_status_change）には、zero_app に SELECT と INSERT だけを与える。
/// </summary>
internal sealed class ReceptionDbContext : TenantScopedDbContext
{
    public ReceptionDbContext(DbContextOptions<ReceptionDbContext> options, TenantScope scope)
        : base(options, scope)
    {
    }

    /// <summary>移行と、移行ファイルを作るときだけに使う。</summary>
    internal ReceptionDbContext(DbContextOptions<ReceptionDbContext> options)
        : base(options)
    {
    }

    public DbSet<DepartmentRow> Departments => Set<DepartmentRow>();

    public DbSet<EncounterRow> Encounters => Set<EncounterRow>();

    public DbSet<StatusChangeRow> StatusChanges => Set<StatusChangeRow>();

    public DbSet<StateRow> States => Set<StateRow>();

    public DbSet<PatientDayRow> PatientDays => Set<PatientDayRow>();

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", ReceptionModule.Schema))
            .UseSnakeCaseNamingConvention();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        configurationBuilder.Properties<PatientId>().HaveConversion<GuidIdentifierValueConverter<PatientId>>();
        configurationBuilder.Properties<StaffId>().HaveConversion<GuidIdentifierValueConverter<StaffId>>();
        configurationBuilder.Properties<EncounterId>().HaveConversion<GuidIdentifierValueConverter<EncounterId>>();
        configurationBuilder.Properties<DepartmentId>().HaveConversion<GuidIdentifierValueConverter<DepartmentId>>();
    }

    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(ReceptionModule.Schema);

        modelBuilder.Entity<DepartmentRow>(entity =>
        {
            entity.ToTable("department", t =>
            {
                t.HasCheckConstraint("ck_department_code", "code ~ '^[0-9A-Za-z]{1,10}$'");
                t.HasCheckConstraint("ck_department_name", "char_length(name) BETWEEN 1 AND 40");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            // active の既定 true は移行の SQL で付ける（EF の既定値にすると、false を入れたときに既定値と見分けられないため）。
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<EncounterRow>(entity =>
        {
            entity.ToTable("encounter", t =>
            {
                t.HasCheckConstraint("ck_encounter_visit_kind", "visit_kind IN ('first','return')");
                t.HasCheckConstraint("ck_encounter_same_day_reason", "same_day_reason IS NULL OR char_length(btrim(same_day_reason)) BETWEEN 1 AND 200");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.AcceptedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.Id });
            entity.HasAlternateKey(x => new { x.TenantId, x.Id, x.PatientId });
            entity.HasIndex(x => new { x.TenantId, x.AcceptedBy, x.CreateRequestId }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.PatientId, x.ServiceDate });
            entity.HasIndex(x => new { x.TenantId, x.ServiceDate });
            entity.HasOne<DepartmentRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.DepartmentId }).HasPrincipalKey(d => new { d.TenantId, d.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StatusChangeRow>(entity =>
        {
            entity.ToTable("encounter_status_change", t =>
            {
                t.HasCheckConstraint("ck_encounter_status_change_sequence", "sequence >= 1");
                t.HasCheckConstraint("ck_encounter_status_change_first", "(sequence = 1) = (from_status IS NULL)");
                t.HasCheckConstraint("ck_encounter_status_change_from_status", $"from_status IS NULL OR from_status IN ({EncounterStatusCodes.SqlList})");
                t.HasCheckConstraint("ck_encounter_status_change_to_status", $"to_status IN ({EncounterStatusCodes.SqlList})");
                t.HasCheckConstraint("ck_encounter_status_change_cause", "cause IN ('accepted','examination_started','record_finalized','billing_submitted','cancelled')");
                t.HasCheckConstraint("ck_encounter_status_change_reason",
                    "(cause = 'cancelled' AND reason IS NOT NULL AND char_length(btrim(reason)) BETWEEN 1 AND 200) OR (cause <> 'cancelled' AND reason IS NULL)");
                t.HasCheckConstraint("ck_encounter_status_change_source",
                    "(cause IN ('record_finalized','billing_submitted')) = (source_id IS NOT NULL)");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.ChangedAt).HasDefaultValueSql("now()");
            entity.HasAlternateKey(x => new { x.TenantId, x.EncounterId, x.Sequence });
            entity.HasAlternateKey(x => new { x.TenantId, x.EncounterId, x.Sequence, x.ToStatus });
            entity.HasOne<EncounterRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.EncounterId }).HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StateRow>(entity =>
        {
            // 守る列（tenant_id・encounter_id）の書き換えを拒むトリガーは移行の SQL にある（EF のモデルには出ない）。
            entity.ToTable("encounter_state");
            entity.HasKey(x => new { x.TenantId, x.EncounterId });
            entity.HasOne<EncounterRow>().WithMany().HasForeignKey(x => new { x.TenantId, x.EncounterId }).HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Restrict);

            // いまの状態は、必ず実在する遷移の行き先と一致する（遷移を書かずに状態だけを変えると DB が拒む。visit-flow.md 5.1節）。
            entity.HasOne<StatusChangeRow>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.EncounterId, x.LastSequence, x.Status })
                .HasPrincipalKey(c => new { c.TenantId, c.EncounterId, c.Sequence, c.ToStatus })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PatientDayRow>(entity =>
        {
            // 書き込みは INSERT … ON CONFLICT DO UPDATE の SQL だけで行う（同じ患者・同じ日の受付の作成を1件ずつにするロック）。
            entity.ToTable("patient_day", t => t.HasCheckConstraint("ck_patient_day_encounter_count", "encounter_count >= 0"));
            entity.HasKey(x => new { x.TenantId, x.PatientId, x.ServiceDate });
        });
    }
}

/// <summary>診療科（医療機関ごとの一覧）。</summary>
internal sealed class DepartmentRow : ITenantScoped
{
    public DepartmentId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required string Code { get; set; }

    public required string Name { get; set; }

    public int DisplayOrder { get; set; }

    public bool Active { get; set; }
}

/// <summary>受付（1件1行、変えない）。保険は持たない（M3 で受付と保険の選択を結ぶ表を足す。visit-flow.md 10.2節）。</summary>
internal sealed class EncounterRow : ITenantScoped
{
    public EncounterId Id { get; set; }

    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public DateOnly ServiceDate { get; set; }

    public DateTimeOffset AcceptedAt { get; set; }

    public StaffId AcceptedBy { get; set; }

    public DepartmentId DepartmentId { get; set; }

    public StaffId AttendingPhysician { get; set; }

    public required string VisitKind { get; set; }

    public string? SameDayReason { get; set; }

    public bool IdentityLinkAcknowledged { get; set; }

    public Guid CreateRequestId { get; set; }
}

/// <summary>状態の遷移（追記だけ）。</summary>
internal sealed class StatusChangeRow : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public EncounterId EncounterId { get; set; }

    public int Sequence { get; set; }

    public string? FromStatus { get; set; }

    public required string ToStatus { get; set; }

    public required string Cause { get; set; }

    public string? Reason { get; set; }

    public Guid? SourceId { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    public StaffId ChangedBy { get; set; }
}

/// <summary>受付のいまの状態（受付ごとに1行。ロックの対象）。</summary>
internal sealed class StateRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public EncounterId EncounterId { get; set; }

    public required string Status { get; set; }

    public int LastSequence { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>同じ患者・同じ日の受付を1件ずつ作るためのロックの行。</summary>
internal sealed class PatientDayRow : ITenantScoped
{
    public TenantId TenantId { get; private set; }

    public PatientId PatientId { get; set; }

    public DateOnly ServiceDate { get; set; }

    public int EncounterCount { get; set; }
}

/// <summary>状態・遷移の契機・来院の種類の符号（visit-flow.md 5.1節）。DB の CHECK と同じ一覧。</summary>
internal static class EncounterStatusCodes
{
    public const string Accepted = "accepted";
    public const string InExamination = "in_examination";
    public const string ExaminationFinished = "examination_finished";
    public const string AwaitingBilling = "awaiting_billing";
    public const string Cancelled = "cancelled";

    public const string SqlList = "'accepted','in_examination','examination_finished','awaiting_billing','cancelled'";

    public static string Code(EncounterStatus status) => status switch
    {
        EncounterStatus.Accepted => Accepted,
        EncounterStatus.InExamination => InExamination,
        EncounterStatus.ExaminationFinished => ExaminationFinished,
        EncounterStatus.AwaitingBilling => AwaitingBilling,
        EncounterStatus.Cancelled => Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    /// <summary>DB に保存した符号を読む（DB の CHECK で一覧の値に限られる）。</summary>
    public static EncounterStatus Parse(string code) => code switch
    {
        Accepted => EncounterStatus.Accepted,
        InExamination => EncounterStatus.InExamination,
        ExaminationFinished => EncounterStatus.ExaminationFinished,
        AwaitingBilling => EncounterStatus.AwaitingBilling,
        Cancelled => EncounterStatus.Cancelled,
        _ => throw new InvalidOperationException("受付の状態の符号が一覧にありません。"),
    };
}

internal static class Causes
{
    public const string Accepted = "accepted";
    public const string ExaminationStarted = "examination_started";
    public const string RecordFinalized = "record_finalized";
    public const string BillingSubmitted = "billing_submitted";
    public const string Cancelled = "cancelled";
}

internal static class VisitKinds
{
    public static string Code(VisitKind kind) => kind switch
    {
        VisitKind.First => "first",
        VisitKind.Return => "return",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static bool TryParse(string? code, out VisitKind kind)
    {
        (var ok, kind) = code switch
        {
            "first" => (true, VisitKind.First),
            "return" => (true, VisitKind.Return),
            _ => (false, default),
        };
        return ok;
    }

    public static VisitKind Parse(string code) => TryParse(code, out var kind) ? kind : throw new InvalidOperationException("来院の種類の符号が一覧にありません。");
}

/// <summary>dotnet ef で移行ファイルを作るときだけ使う。実際のDBには接続しない。</summary>
internal sealed class ReceptionDbContextDesignTimeFactory : IDesignTimeDbContextFactory<ReceptionDbContext>
{
    public ReceptionDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ReceptionDbContext>();
        ReceptionDbContext.Configure(options, "Host=localhost;Database=design_time_only");
        return new ReceptionDbContext(options.Options);
    }
}
