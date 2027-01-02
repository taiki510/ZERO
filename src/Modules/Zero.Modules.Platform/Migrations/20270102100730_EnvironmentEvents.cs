using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Zero.Modules.Platform.Migrations
{
    /// <summary>
    /// 環境の記録（#1643、docs/specs/db-backup-restore.md 5.2、ADR-0072）。表は EF のモデルに入れない（<see cref="EnvironmentRecords"/> の説明）。
    /// <para>この表の行を書き直す移行（列の型の変更、UPDATE、書き直す既定値の付いた列の追加）を後から作ってはならない：行の xmin が変わり、
    /// 動いている環境の門が閉じる。足してよいのは、NULL でよい列だけ。この表へ、ほかの表から外部キーを張らない（pg_restore --clean が作り直せなくなる）。</para>
    /// <para>始めからの環境の行（initial）は、ここに書かない：この表ができる前の世代を戻して移行したときに、門が最初から開く。書くのは DatabaseMigrator。</para>
    /// </summary>
    public partial class EnvironmentEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE TABLE platform.environment_event (
                    id uuid NOT NULL CONSTRAINT pk_environment_event PRIMARY KEY,
                    seq bigint NOT NULL,
                    system_identifier bigint NOT NULL,
                    database_oid oid NOT NULL,
                    written_xid xid NOT NULL,
                    kind text NOT NULL,
                    recovered_to timestamptz NULL,
                    backup_id text NULL,
                    recorded_at timestamptz NOT NULL DEFAULT now(),
                    recorded_by text NULL,
                    note text NULL,
                    CONSTRAINT ck_environment_event_seq CHECK (seq >= 1),
                    CONSTRAINT ck_environment_event_kind CHECK (kind IN ('initial', 'recovery')),
                    CONSTRAINT ck_environment_event_initial CHECK (kind <> 'initial' OR (recovered_to IS NULL AND backup_id IS NULL)),
                    CONSTRAINT ck_environment_event_recovery CHECK (kind <> 'recovery' OR (recorded_by IS NOT NULL AND btrim(recorded_by) <> '')),
                    CONSTRAINT ck_environment_event_recovered_to CHECK (recovered_to IS NULL OR recovered_to <= recorded_at),
                    CONSTRAINT ck_environment_event_lengths CHECK (
                        (recorded_by IS NULL OR char_length(recorded_by) <= 100)
                        AND (backup_id IS NULL OR char_length(backup_id) BETWEEN 1 AND 200)
                        AND (note IS NULL OR char_length(note) <= 500))
                );
                """);

            // 番号は、環境の組ごとに増えるだけ。一意の索引でなくトリガーで守るのは、写しの履歴（別の組の行）を、そのまま流し込めるようにするため。
            // 書く側は表をロックしてから番号を決める（EnvironmentRecords）。
            migrationBuilder.Sql(
                """
                CREATE FUNCTION platform.environment_event_seq_grows() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM platform.environment_event e
                        WHERE e.system_identifier = NEW.system_identifier AND e.database_oid = NEW.database_oid AND e.seq >= NEW.seq) THEN
                        RAISE EXCEPTION USING ERRCODE = 'ZE002', MESSAGE = 'platform.environment_event seq must grow within an environment';
                    END IF;
                    RETURN NEW;
                END $$;
                CREATE TRIGGER environment_event_seq_grows BEFORE INSERT ON platform.environment_event
                    FOR EACH ROW EXECUTE FUNCTION platform.environment_event_seq_grows();
                """);
            migrationBuilder.Sql(
                """
                CREATE FUNCTION platform.environment_event_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION USING ERRCODE = 'ZE001', MESSAGE = 'platform.environment_event is append-only';
                END $$;
                CREATE TRIGGER environment_event_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON platform.environment_event
                    FOR EACH STATEMENT EXECUTE FUNCTION platform.environment_event_append_only();
                """);
            migrationBuilder.Sql("GRANT SELECT ON platform.environment_event TO zero_app;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE platform.environment_event; DROP FUNCTION platform.environment_event_append_only();");
            migrationBuilder.Sql("DROP FUNCTION platform.environment_event_seq_grows();");
        }
    }
}
