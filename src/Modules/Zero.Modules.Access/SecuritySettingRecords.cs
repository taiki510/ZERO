using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Access;

/// <summary>
/// 認証の設定（auth.*）の変更の履歴（access.auth_setting_change。追記だけ：zero_app には INSERT と SELECT だけ。#84 の実装F、
/// docs/specs/staff-administration.md 11.1）。版番号はキーごとに1から。監査ログはこの行を対象として指し、キー・値・理由は監査に入れない。
/// </summary>
internal sealed class AuthSettingChange : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public required string Key { get; set; }

    /// <summary>前と後の値（JSON の整数）。既定値のときは null。</summary>
    public string? OldValue { get; set; }

    public string? NewValue { get; set; }

    public required string Reason { get; set; }

    public long Revision { get; set; }

    public UserId ChangedBy { get; set; }

    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>
/// 安全設定の差の一覧を確かめた記録（access.security_review。追記だけ。同11.3）。写しは消せないので、職員は ID だけで持ち、
/// 氏名・利用者ID・理由は入れない。監査ログはこの行を対象として指す。
/// </summary>
internal sealed class SecurityReview : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    /// <summary>確かめたときの値の写し（<see cref="SecuritySnapshot"/>）。</summary>
    public required string Snapshot { get; set; }

    /// <summary>写しの SHA-256（16進の小文字）。画面が見た写しと同じことを確かめるのに使う。</summary>
    public required string SnapshotHash { get; set; }

    /// <summary>確かめたときのアプリの版。更新で既定値や項目が変わったときに、差の出どころを追える。</summary>
    public required string AppVersion { get; set; }

    public UserId ReviewedBy { get; set; }

    public DateTimeOffset ReviewedAt { get; set; }
}

/// <summary>上の2つの表の形。行単位のセキュリティ・zero_app の権限は、移行 SecuritySettings の SQL。</summary>
internal static class SecuritySettingModel
{
    /// <summary>JSON の整数で、キーごとの範囲の中か（既定値の null も可）。型を先に確かめてから数に直す（数でない値で変換の誤りにしない）。</summary>
    private static string ValueCheck(string column) =>
        $"{column} IS NULL OR CASE WHEN jsonb_typeof({column}) = 'number' THEN CASE key "
        + string.Concat(AuthSettings.All.Select(s => $"WHEN '{s.Key}' THEN ({column})::numeric BETWEEN {s.Range.Min} AND {s.Range.Max} AND ({column})::numeric = trunc(({column})::numeric) "))
        + "ELSE false END ELSE false END";

    public static void Build(ModelBuilder modelBuilder, GuidIdentifierValueConverter<UserId> userId)
    {
        modelBuilder.Entity<AuthSettingChange>(entity =>
        {
            entity.ToTable("auth_setting_change", t =>
            {
                t.HasCheckConstraint("ck_auth_setting_change_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                t.HasCheckConstraint("ck_auth_setting_change_key", $"key IN ({string.Join(", ", AuthSettings.All.Select(s => $"'{s.Key}'"))})");
                t.HasCheckConstraint("ck_auth_setting_change_old_value", ValueCheck("old_value"));
                t.HasCheckConstraint("ck_auth_setting_change_new_value", ValueCheck("new_value"));
                t.HasCheckConstraint("ck_auth_setting_change_reason", $"btrim(reason) <> '' AND char_length(reason) <= {PermissionSettings.ReasonMaxLength}");
                t.HasCheckConstraint("ck_auth_setting_change_revision", "revision >= 1");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Key).IsRequired();
            entity.Property(x => x.OldValue).HasColumnType("jsonb");
            entity.Property(x => x.NewValue).HasColumnType("jsonb");
            entity.Property(x => x.Reason).IsRequired();
            entity.Property(x => x.ChangedBy).HasConversion(userId).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.Key, x.Revision }).IsUnique();
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ChangedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SecurityReview>(entity =>
        {
            entity.ToTable("security_review", t =>
            {
                t.HasCheckConstraint("ck_security_review_id_not_empty", "id <> '00000000-0000-0000-0000-000000000000'");
                t.HasCheckConstraint("ck_security_review_snapshot", "jsonb_typeof(snapshot) = 'object'");
                t.HasCheckConstraint("ck_security_review_snapshot_hash", "snapshot_hash ~ '^[0-9a-f]{64}$'");
                t.HasCheckConstraint("ck_security_review_app_version", "btrim(app_version) <> '' AND char_length(app_version) <= 200");
            });
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Snapshot).HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.SnapshotHash).IsRequired();
            entity.Property(x => x.AppVersion).IsRequired();
            entity.Property(x => x.ReviewedBy).HasConversion(userId).IsRequired();
            entity.HasIndex(x => new { x.TenantId, x.ReviewedAt });
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(x => new { x.TenantId, x.ReviewedBy })
                .HasPrincipalKey(u => new { u.TenantId, u.Id }).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
