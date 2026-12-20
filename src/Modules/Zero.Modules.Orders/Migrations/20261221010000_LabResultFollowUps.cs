using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

namespace Zero.Modules.Orders.Migrations;

/// <summary>
/// 検査結果への対応の指示と記録（#536、docs/specs/lab-result-followups.md 5節、ADR-0057）：対応の種類（設定）、指示、対応の記録（試み・完了・誤記の印）、
/// 取り下げ、訂正の印の確かめ、取消の知らせの確かめ、取り込めていない訂正の確かめ。種類のほかは追記だけ（アプリに UPDATE・DELETE を与えず、所有者を含めて
/// 書き換え・削除・TRUNCATE をトリガーで拒む）。状態の列は持たず、行から決める（6.1）。指示・記録・確かめの患者・報告・結び付けは複合の外部キーで揃え（3.1）、
/// 取消・取り下げ・閉じた指示への行は BEFORE INSERT のトリガーが報告の勧告ロックの下で拒む（5節。アプリの 409 の最後の守り）。
/// NULL になれる列を含む CHECK は、NULL を当てた行で拒まれる形に書く（lessons「バックエンドとDB」の CHECK と NULL）。
/// </summary>
[DbContext(typeof(OrdersDbContext))]
[Migration("20261221010000_LabResultFollowUps")]
public sealed class LabResultFollowUps : Migration
{
    /// <summary>この移行で足す追記だけの表（OrdersModule.AppendOnlyTables と同じ）。</summary>
    private static readonly string[] AppendOnlyTables =
    [
        "lab_followup", "lab_followup_action", "lab_followup_withdrawal", "lab_followup_correction_ack", "lab_followup_unlink_ack", "lab_followup_blocked_ack",
    ];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        const string guard = OrdersModule.LabFollowUpGuardSqlState;

        // ---- 対応の種類（5.1） ----
        migrationBuilder.Sql("""
            CREATE TABLE orders.lab_followup_kind (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                code text NOT NULL,
                name text NOT NULL,
                handling text NOT NULL,
                assignee_role text NOT NULL,
                active boolean NOT NULL,
                display_order smallint NOT NULL,
                updated_at timestamptz NOT NULL DEFAULT now(),
                updated_by uuid NOT NULL,
                CONSTRAINT pk_lab_followup_kind PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_lab_followup_kind_code UNIQUE (tenant_id, code),
                CONSTRAINT ck_lab_followup_kind_code CHECK (code ~ '^[a-z][a-z0-9_]{1,31}$'),
                CONSTRAINT ck_lab_followup_kind_name CHECK (char_length(btrim(name)) >= 1 AND char_length(name) <= 30),
                CONSTRAINT ck_lab_followup_kind_handling CHECK (handling IN ('contact', 'explain_at_visit')),
                CONSTRAINT ck_lab_followup_kind_assignee_role CHECK (assignee_role IN ('nurse', 'clerk', 'physician')),
                CONSTRAINT ck_lab_followup_kind_explain_by_physician CHECK (handling <> 'explain_at_visit' OR assignee_role = 'physician'),
                CONSTRAINT ck_lab_followup_kind_display_order CHECK (display_order >= 1)
            );
            """);

        // 符号・扱い・担当の職種・医療機関・ID は書き換えさせない（出ている指示の扱いと担当の一覧を後から変えない。5.1）。消させない。
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.lab_followup_kind_keep_identity() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF TG_OP = 'DELETE' OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.id IS DISTINCT FROM OLD.id OR NEW.code IS DISTINCT FROM OLD.code
                   OR NEW.handling IS DISTINCT FROM OLD.handling OR NEW.assignee_role IS DISTINCT FROM OLD.assignee_role THEN
                    RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_followup_kind の符号・扱い・担当の職種は変えられず、行は消せません（名前・active・並びだけ変えられる）';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_followup_kind_keep_identity BEFORE UPDATE OR DELETE ON orders.lab_followup_kind
            FOR EACH ROW EXECUTE FUNCTION orders.lab_followup_kind_keep_identity();
            """);

        // ---- 指示（5.2） ----
        migrationBuilder.Sql("""
            CREATE TABLE orders.lab_followup (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                report_id uuid NOT NULL,
                link_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                review_id uuid NOT NULL,
                kind_id uuid NOT NULL,
                memo text,
                instructed_by uuid NOT NULL,
                instructed_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_lab_followup PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_lab_followup_request UNIQUE (tenant_id, instructed_by, request_id),
                CONSTRAINT ak_lab_followup_patient UNIQUE (tenant_id, id, patient_id),
                CONSTRAINT ak_lab_followup_report UNIQUE (tenant_id, id, report_id),
                CONSTRAINT ak_lab_followup_link_patient UNIQUE (tenant_id, id, link_id, patient_id),
                CONSTRAINT ck_lab_followup_memo CHECK (memo IS NULL OR (char_length(btrim(memo)) >= 1 AND char_length(memo) <= 500)),
                CONSTRAINT fk_lab_followup_link_patient FOREIGN KEY (tenant_id, link_id, patient_id)
                    REFERENCES orders.lab_result_link (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_followup_link_report FOREIGN KEY (tenant_id, link_id, report_id)
                    REFERENCES orders.lab_result_link (tenant_id, id, report_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_followup_review FOREIGN KEY (tenant_id, review_id, link_id, patient_id)
                    REFERENCES orders.lab_result_review (tenant_id, id, link_id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_followup_kind FOREIGN KEY (tenant_id, kind_id) REFERENCES orders.lab_followup_kind (tenant_id, id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_followup_tenant_id_link_id ON orders.lab_followup (tenant_id, link_id);
            CREATE INDEX ix_lab_followup_tenant_id_report_id ON orders.lab_followup (tenant_id, report_id);
            CREATE INDEX ix_lab_followup_tenant_id_patient_id ON orders.lab_followup (tenant_id, patient_id);
            CREATE INDEX ix_lab_followup_tenant_id_kind_id ON orders.lab_followup (tenant_id, kind_id);
            CREATE INDEX ix_lab_followup_tenant_id_review_id ON orders.lab_followup (tenant_id, review_id, link_id, patient_id);
            """);

        // ---- 対応の記録（5.3） ----
        migrationBuilder.Sql("""
            CREATE TABLE orders.lab_followup_action (
                tenant_id uuid NOT NULL,
                id uuid NOT NULL,
                followup_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                entry_kind text NOT NULL,
                occurred_at timestamptz,
                method text,
                result text,
                encounter_id uuid,
                note text,
                retracts_action_id uuid,
                after_unlink boolean,
                recorded_by uuid NOT NULL,
                recorded_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_lab_followup_action PRIMARY KEY (tenant_id, id),
                CONSTRAINT ak_lab_followup_action_request UNIQUE (tenant_id, recorded_by, request_id),
                CONSTRAINT ak_lab_followup_action_followup UNIQUE (tenant_id, followup_id, id),
                CONSTRAINT ck_lab_followup_action_entry_kind CHECK (entry_kind IN ('attempt', 'completion', 'retraction')),
                CONSTRAINT ck_lab_followup_action_method CHECK (method IS NULL OR method IN ('phone', 'letter', 'in_person', 'explained_at_visit', 'other')),
                CONSTRAINT ck_lab_followup_action_result CHECK (result IS NULL OR result IN ('reached', 'not_reached', 'message_left', 'wrong_number', 'other')),
                CONSTRAINT ck_lab_followup_action_note CHECK (note IS NULL OR (char_length(btrim(note)) >= 1 AND char_length(note) <= 500)),
                CONSTRAINT ck_lab_followup_action_attempt CHECK (entry_kind <> 'attempt' OR (
                    occurred_at IS NOT NULL AND method IS NOT NULL AND result IS NOT NULL AND method <> 'explained_at_visit' AND encounter_id IS NULL
                    AND retracts_action_id IS NULL AND after_unlink IS NULL AND ((method <> 'other' AND result <> 'other') OR note IS NOT NULL))),
                CONSTRAINT ck_lab_followup_action_completion CHECK (entry_kind <> 'completion' OR (
                    occurred_at IS NOT NULL AND method IS NOT NULL AND result IS NULL AND retracts_action_id IS NULL AND after_unlink IS NULL
                    AND (method = 'explained_at_visit') = (encounter_id IS NOT NULL) AND (method <> 'other' OR note IS NOT NULL))),
                CONSTRAINT ck_lab_followup_action_retraction CHECK (entry_kind <> 'retraction' OR (
                    retracts_action_id IS NOT NULL AND note IS NOT NULL AND after_unlink IS NOT NULL
                    AND occurred_at IS NULL AND method IS NULL AND result IS NULL AND encounter_id IS NULL)),
                CONSTRAINT ck_lab_followup_action_not_self CHECK (retracts_action_id IS NULL OR retracts_action_id <> id),
                CONSTRAINT ck_lab_followup_action_occurred_at CHECK (occurred_at IS NULL OR occurred_at <= recorded_at),
                CONSTRAINT fk_lab_followup_action_followup FOREIGN KEY (tenant_id, followup_id, patient_id)
                    REFERENCES orders.lab_followup (tenant_id, id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_followup_action_retracts FOREIGN KEY (tenant_id, followup_id, retracts_action_id)
                    REFERENCES orders.lab_followup_action (tenant_id, followup_id, id) ON DELETE RESTRICT
            );
            CREATE UNIQUE INDEX ux_lab_followup_action_retracts ON orders.lab_followup_action (tenant_id, retracts_action_id) WHERE retracts_action_id IS NOT NULL;
            CREATE INDEX ix_lab_followup_action_tenant_id_followup_id ON orders.lab_followup_action (tenant_id, followup_id, patient_id);
            """);

        // ---- 取り下げ（5.4）・訂正の印の確かめ（5.5）・取消の知らせの確かめ（5.6）・取り込めていない訂正の確かめ（5.7） ----
        migrationBuilder.Sql("""
            CREATE TABLE orders.lab_followup_withdrawal (
                tenant_id uuid NOT NULL,
                followup_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                reason text NOT NULL,
                withdrawn_by uuid NOT NULL,
                withdrawn_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_lab_followup_withdrawal PRIMARY KEY (tenant_id, followup_id),
                CONSTRAINT ak_lab_followup_withdrawal_request UNIQUE (tenant_id, withdrawn_by, request_id),
                CONSTRAINT ck_lab_followup_withdrawal_reason CHECK (char_length(btrim(reason)) >= 1 AND char_length(reason) <= 500),
                CONSTRAINT fk_lab_followup_withdrawal_followup FOREIGN KEY (tenant_id, followup_id, patient_id)
                    REFERENCES orders.lab_followup (tenant_id, id, patient_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_followup_withdrawal_followup_patient ON orders.lab_followup_withdrawal (tenant_id, followup_id, patient_id);

            CREATE TABLE orders.lab_followup_correction_ack (
                tenant_id uuid NOT NULL,
                followup_id uuid NOT NULL,
                correction_id uuid NOT NULL,
                report_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                acked_by uuid NOT NULL,
                acked_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_lab_followup_correction_ack PRIMARY KEY (tenant_id, followup_id, correction_id),
                CONSTRAINT ak_lab_followup_correction_ack_request UNIQUE (tenant_id, acked_by, request_id),
                CONSTRAINT fk_lab_followup_correction_ack_followup_report FOREIGN KEY (tenant_id, followup_id, report_id)
                    REFERENCES orders.lab_followup (tenant_id, id, report_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_followup_correction_ack_correction FOREIGN KEY (tenant_id, correction_id, report_id)
                    REFERENCES orders.lab_report_correction (tenant_id, id, report_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_followup_correction_ack_followup_patient FOREIGN KEY (tenant_id, followup_id, patient_id)
                    REFERENCES orders.lab_followup (tenant_id, id, patient_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_followup_correction_ack_correction ON orders.lab_followup_correction_ack (tenant_id, correction_id, report_id);

            CREATE TABLE orders.lab_followup_unlink_ack (
                tenant_id uuid NOT NULL,
                followup_id uuid NOT NULL,
                link_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                note text,
                acked_by uuid NOT NULL,
                acked_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_lab_followup_unlink_ack PRIMARY KEY (tenant_id, followup_id),
                CONSTRAINT ak_lab_followup_unlink_ack_request UNIQUE (tenant_id, acked_by, request_id),
                CONSTRAINT ck_lab_followup_unlink_ack_note CHECK (note IS NULL OR (char_length(btrim(note)) >= 1 AND char_length(note) <= 500)),
                CONSTRAINT fk_lab_followup_unlink_ack_unlink FOREIGN KEY (tenant_id, link_id, patient_id)
                    REFERENCES orders.lab_result_unlink (tenant_id, link_id, patient_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_followup_unlink_ack_followup FOREIGN KEY (tenant_id, followup_id, link_id, patient_id)
                    REFERENCES orders.lab_followup (tenant_id, id, link_id, patient_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_followup_unlink_ack_unlink ON orders.lab_followup_unlink_ack (tenant_id, link_id, patient_id);

            CREATE TABLE orders.lab_followup_blocked_ack (
                tenant_id uuid NOT NULL,
                followup_id uuid NOT NULL,
                rejection_id uuid NOT NULL,
                report_id uuid NOT NULL,
                patient_id uuid NOT NULL,
                acked_by uuid NOT NULL,
                acked_at timestamptz NOT NULL DEFAULT now(),
                request_id uuid NOT NULL,
                CONSTRAINT pk_lab_followup_blocked_ack PRIMARY KEY (tenant_id, followup_id, rejection_id),
                CONSTRAINT ak_lab_followup_blocked_ack_request UNIQUE (tenant_id, acked_by, request_id),
                CONSTRAINT fk_lab_followup_blocked_ack_rejection FOREIGN KEY (tenant_id, rejection_id, report_id)
                    REFERENCES orders.lab_result_import_rejection_report (tenant_id, rejection_id, report_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_followup_blocked_ack_followup_report FOREIGN KEY (tenant_id, followup_id, report_id)
                    REFERENCES orders.lab_followup (tenant_id, id, report_id) ON DELETE RESTRICT,
                CONSTRAINT fk_lab_followup_blocked_ack_followup_patient FOREIGN KEY (tenant_id, followup_id, patient_id)
                    REFERENCES orders.lab_followup (tenant_id, id, patient_id) ON DELETE RESTRICT
            );
            CREATE INDEX ix_lab_followup_blocked_ack_rejection ON orders.lab_followup_blocked_ack (tenant_id, rejection_id, report_id);
            """);

        // ---- BEFORE INSERT のトリガー（5節）。報告の勧告ロック（LabResultStore.LockReportAsync と同じ鍵）を取ってから確かめる。文言に行の値を入れない ----
        // 条件はトリガーの本体に書き込む（補助の関数にすると、実行用の利用者に関数の実行の権限が要る。権限を足さずに済ませる）。
        static string LockOf(string t, string r) =>
            $"pg_advisory_xact_lock(hashtextextended('{OrdersModule.LabReportLockPrefix}' || {t}::text || ':' || {r}::text, {OrdersModule.LabReportLockSeed}))";
        static string UnlinkedOf(string t, string f) =>
            $"EXISTS (SELECT 1 FROM orders.lab_followup x JOIN orders.lab_result_unlink u ON u.tenant_id = x.tenant_id AND u.link_id = x.link_id WHERE x.tenant_id = {t} AND x.id = {f})";
        static string LiveCompletionOf(string t, string f) =>
            $"EXISTS (SELECT 1 FROM orders.lab_followup_action a WHERE a.tenant_id = {t} AND a.followup_id = {f} AND a.entry_kind = 'completion' "
            + "AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_action z WHERE z.tenant_id = a.tenant_id AND z.retracts_action_id = a.id))";
        const string ReportOfNew = "SELECT x.report_id INTO report FROM orders.lab_followup x WHERE x.tenant_id = NEW.tenant_id AND x.id = NEW.followup_id";
        migrationBuilder.Sql($$"""
            CREATE FUNCTION orders.lab_followup_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                PERFORM {{LockOf("NEW.tenant_id", "NEW.report_id")}};
                IF EXISTS (SELECT 1 FROM orders.lab_result_unlink u WHERE u.tenant_id = NEW.tenant_id AND u.link_id = NEW.link_id) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_followup：取り消した結び付けには指示を足せません';
                END IF;
                IF EXISTS (SELECT 1 FROM orders.lab_followup x WHERE x.tenant_id = NEW.tenant_id AND x.link_id = NEW.link_id AND x.kind_id = NEW.kind_id AND x.id <> NEW.id
                             AND NOT EXISTS (SELECT 1 FROM orders.lab_followup_withdrawal w WHERE w.tenant_id = x.tenant_id AND w.followup_id = x.id)
                             AND NOT {{LiveCompletionOf("x.tenant_id", "x.id")}}) THEN
                    RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_followup：同じ結び付け・同じ種類の開いた指示があります';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_followup_guard BEFORE INSERT ON orders.lab_followup FOR EACH ROW EXECUTE FUNCTION orders.lab_followup_guard();

            CREATE FUNCTION orders.lab_followup_action_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                report uuid;
                unlinked boolean;
            BEGIN
                {{ReportOfNew}};
                IF report IS NULL THEN
                    RETURN NEW; -- 外部キーが拒む
                END IF;
                PERFORM {{LockOf("NEW.tenant_id", "report")}};
                unlinked := {{UnlinkedOf("NEW.tenant_id", "NEW.followup_id")}};
                IF NEW.entry_kind IN ('attempt', 'completion') THEN
                    IF EXISTS (SELECT 1 FROM orders.lab_followup_withdrawal w WHERE w.tenant_id = NEW.tenant_id AND w.followup_id = NEW.followup_id) THEN
                        RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_followup_action：取り下げた指示には記録を足せません';
                    END IF;
                    IF unlinked THEN
                        RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_followup_action：結び付けを取り消した指示には記録を足せません';
                    END IF;
                    IF {{LiveCompletionOf("NEW.tenant_id", "NEW.followup_id")}} THEN
                        RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_followup_action：対応済みの指示には記録を足せません';
                    END IF;
                ELSIF NEW.entry_kind = 'retraction' THEN
                    IF NEW.after_unlink IS NULL OR NEW.retracts_action_id IS NULL THEN
                        RETURN NEW; -- CHECK が拒む
                    END IF;
                    IF EXISTS (SELECT 1 FROM orders.lab_followup_action a WHERE a.tenant_id = NEW.tenant_id AND a.id = NEW.retracts_action_id AND a.entry_kind = 'retraction') THEN
                        RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_followup_action：誤記の印には誤記の印を付けられません';
                    END IF;
                    IF NEW.after_unlink IS DISTINCT FROM unlinked THEN
                        RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_followup_action：after_unlink が結び付けの取消の有無と合いません';
                    END IF;
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_followup_action_guard BEFORE INSERT ON orders.lab_followup_action FOR EACH ROW EXECUTE FUNCTION orders.lab_followup_action_guard();

            CREATE FUNCTION orders.lab_followup_withdrawal_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                report uuid;
            BEGIN
                {{ReportOfNew}};
                IF report IS NULL THEN
                    RETURN NEW; -- 外部キーが拒む
                END IF;
                PERFORM {{LockOf("NEW.tenant_id", "report")}};
                IF {{UnlinkedOf("NEW.tenant_id", "NEW.followup_id")}} OR {{LiveCompletionOf("NEW.tenant_id", "NEW.followup_id")}} THEN
                    RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = 'orders.lab_followup_withdrawal：閉じた・止まった指示は取り下げられません';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_followup_withdrawal_guard BEFORE INSERT ON orders.lab_followup_withdrawal FOR EACH ROW EXECUTE FUNCTION orders.lab_followup_withdrawal_guard();

            CREATE FUNCTION orders.lab_followup_ack_guard() RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                PERFORM {{LockOf("NEW.tenant_id", "NEW.report_id")}};
                IF {{UnlinkedOf("NEW.tenant_id", "NEW.followup_id")}} THEN
                    RAISE EXCEPTION USING ERRCODE = '{{guard}}', MESSAGE = format('orders.%s：結び付けを取り消した指示には確かめを足せません', TG_TABLE_NAME);
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER lab_followup_correction_ack_guard BEFORE INSERT ON orders.lab_followup_correction_ack FOR EACH ROW EXECUTE FUNCTION orders.lab_followup_ack_guard();
            CREATE TRIGGER lab_followup_blocked_ack_guard BEFORE INSERT ON orders.lab_followup_blocked_ack FOR EACH ROW EXECUTE FUNCTION orders.lab_followup_ack_guard();
            """);

        // 追記だけ（#533 の関数を使う）。医療機関ごとの分離と、実行用の利用者の権限（5節の表）。DELETE はどの表にも与えない。
        foreach (var table in AppendOnlyTables)
        {
            migrationBuilder.Sql($"""
                CREATE TRIGGER {table}_immutable BEFORE UPDATE OR DELETE ON orders.{table} FOR EACH ROW EXECUTE FUNCTION orders.lab_result_row_immutable();
                CREATE TRIGGER {table}_no_truncate BEFORE TRUNCATE ON orders.{table} FOR EACH STATEMENT EXECUTE FUNCTION orders.lab_result_row_immutable();
                """);
            migrationBuilder.EnableTenantIsolation("orders", table);
            migrationBuilder.Sql($"GRANT SELECT, INSERT ON orders.{table} TO zero_app;");
        }

        migrationBuilder.EnableTenantIsolation("orders", "lab_followup_kind");
        migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON orders.lab_followup_kind TO zero_app;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS orders.lab_followup_blocked_ack;
            DROP TABLE IF EXISTS orders.lab_followup_unlink_ack;
            DROP TABLE IF EXISTS orders.lab_followup_correction_ack;
            DROP TABLE IF EXISTS orders.lab_followup_withdrawal;
            DROP TABLE IF EXISTS orders.lab_followup_action;
            DROP TABLE IF EXISTS orders.lab_followup;
            DROP TABLE IF EXISTS orders.lab_followup_kind;
            DROP FUNCTION IF EXISTS orders.lab_followup_ack_guard();
            DROP FUNCTION IF EXISTS orders.lab_followup_withdrawal_guard();
            DROP FUNCTION IF EXISTS orders.lab_followup_action_guard();
            DROP FUNCTION IF EXISTS orders.lab_followup_guard();
            DROP FUNCTION IF EXISTS orders.lab_followup_kind_keep_identity();
            """);
    }
}
