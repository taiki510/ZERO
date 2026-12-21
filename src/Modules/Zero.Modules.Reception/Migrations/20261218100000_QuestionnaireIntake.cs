using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.Reception.Migrations
{
    /// <summary>
    /// 問診の取り込みと確認（#546、docs/specs/questionnaire-intake.md 5節、ADR-0054）。表・制約・トリガー・行単位のセキュリティ・権限を SQL で作る。
    /// 問診の表は EF のモデルに載せない（読み書きは QuestionnaireStore が作業の単位の接続で SQL を送る）。そのため、モデルの写し（スナップショット）は変わらない。
    /// 制約とトリガーは EF のモデルに出ないので、ここが正本（lessons：migrationBuilder.Sql で作った制約は EF のモデルに出ない）。
    /// </summary>
    [DbContext(typeof(ReceptionDbContext))]
    [Migration("20261218100000_QuestionnaireIntake")]
    public partial class QuestionnaireIntake : Migration
    {
        internal static readonly string[] Tables =
        [
            "questionnaire_item", "questionnaire_item_change", "questionnaire", "questionnaire_change", "questionnaire_state", "questionnaire_link",
            "questionnaire_unlink", "questionnaire_entry_version", "questionnaire_answer", "questionnaire_image", "questionnaire_image_content",
            "questionnaire_image_removal", "questionnaire_confirmation",
        ];

        /// <summary>制御文字（改行を含む）を許さない文字の正規表現。</summary>
        private const string NoControl = "'[\\x01-\\x1f\\x7f]'";

        /// <summary>改行（LF・CR）とタブだけを許す文字の正規表現。</summary>
        private const string NoControlExceptNewline = "'[\\x01-\\x08\\x0b\\x0c\\x0e-\\x1f\\x7f]'";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($$"""
                CREATE TABLE reception.questionnaire_item (
                    id uuid NOT NULL PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    code text NOT NULL CONSTRAINT ck_questionnaire_item_code CHECK (code ~ '^[a-z0-9_]{1,40}$'),
                    kind text NOT NULL CONSTRAINT ck_questionnaire_item_kind CHECK (kind IN ('text','presence')),
                    standard_kind text NULL CONSTRAINT ck_questionnaire_item_standard_kind CHECK (standard_kind IN ('chief_complaint','onset','current_medications','allergies')),
                    name text NOT NULL CONSTRAINT ck_questionnaire_item_name CHECK (char_length(name) BETWEEN 1 AND 40 AND name !~ {{NoControl}}),
                    display_order integer NOT NULL,
                    active boolean NOT NULL DEFAULT true,
                    revision integer NOT NULL DEFAULT 1 CONSTRAINT ck_questionnaire_item_revision CHECK (revision >= 1),
                    CONSTRAINT ck_questionnaire_item_standard_pair CHECK (standard_kind IS NULL
                        OR (standard_kind IN ('chief_complaint','onset') AND kind = 'text')
                        OR (standard_kind IN ('current_medications','allergies') AND kind = 'presence')),
                    CONSTRAINT ux_questionnaire_item_code UNIQUE (tenant_id, code),
                    CONSTRAINT ux_questionnaire_item_tenant_id UNIQUE (tenant_id, id),
                    CONSTRAINT ux_questionnaire_item_kind UNIQUE (tenant_id, id, kind)
                );
                CREATE UNIQUE INDEX ux_questionnaire_item_active_standard ON reception.questionnaire_item (tenant_id, standard_kind) WHERE active AND standard_kind IS NOT NULL;

                CREATE TABLE reception.questionnaire_item_change (
                    id uuid NOT NULL PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    item_id uuid NOT NULL,
                    kind text NOT NULL CONSTRAINT ck_questionnaire_item_change_kind CHECK (kind IN ('created','updated')),
                    name text NOT NULL,
                    display_order integer NOT NULL,
                    active boolean NOT NULL,
                    revision integer NOT NULL,
                    changed_by uuid NOT NULL,
                    changed_at timestamptz NOT NULL DEFAULT now(),
                    CONSTRAINT ux_questionnaire_item_change_revision UNIQUE (tenant_id, item_id, revision),
                    -- 外部キーは医療機関を含める（別の医療機関の項目を指せない。tenant-isolation.md 4.3節、TenantCatalogTests）
                    CONSTRAINT fk_questionnaire_item_change_item FOREIGN KEY (tenant_id, item_id) REFERENCES reception.questionnaire_item (tenant_id, id) ON DELETE RESTRICT
                );

                CREATE TABLE reception.questionnaire (
                    id uuid NOT NULL PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    created_by uuid NOT NULL,
                    created_at timestamptz NOT NULL DEFAULT now(),
                    create_request_id uuid NOT NULL,
                    CONSTRAINT ux_questionnaire_tenant_id UNIQUE (tenant_id, id),
                    CONSTRAINT ux_questionnaire_request UNIQUE (tenant_id, created_by, create_request_id)
                );

                CREATE TABLE reception.questionnaire_change (
                    tenant_id uuid NOT NULL,
                    questionnaire_id uuid NOT NULL,
                    change_number integer NOT NULL CONSTRAINT ck_questionnaire_change_number CHECK (change_number >= 1),
                    previous_change_number integer NULL,
                    kind text NOT NULL CONSTRAINT ck_questionnaire_change_kind CHECK (kind IN ('linked','unlinked','entry_saved','image_attached','image_removed')),
                    changed_by uuid NOT NULL,
                    changed_at timestamptz NOT NULL DEFAULT now(),
                    CONSTRAINT pk_questionnaire_change PRIMARY KEY (tenant_id, questionnaire_id, change_number),
                    CONSTRAINT fk_questionnaire_change_questionnaire FOREIGN KEY (tenant_id, questionnaire_id) REFERENCES reception.questionnaire (tenant_id, id) ON DELETE RESTRICT,
                    CONSTRAINT fk_questionnaire_change_previous FOREIGN KEY (tenant_id, questionnaire_id, previous_change_number)
                        REFERENCES reception.questionnaire_change (tenant_id, questionnaire_id, change_number) ON DELETE RESTRICT,
                    CONSTRAINT ck_questionnaire_change_chain CHECK ((change_number = 1 AND previous_change_number IS NULL)
                        OR (change_number > 1 AND previous_change_number IS NOT NULL AND previous_change_number = change_number - 1)),
                    CONSTRAINT ck_questionnaire_change_first_linked CHECK (change_number <> 1 OR kind = 'linked'),
                    CONSTRAINT ux_questionnaire_change_kind UNIQUE (tenant_id, questionnaire_id, change_number, kind)
                );

                CREATE TABLE reception.questionnaire_state (
                    tenant_id uuid NOT NULL,
                    questionnaire_id uuid NOT NULL,
                    last_change_number integer NOT NULL,
                    CONSTRAINT pk_questionnaire_state PRIMARY KEY (tenant_id, questionnaire_id),
                    CONSTRAINT fk_questionnaire_state_questionnaire FOREIGN KEY (tenant_id, questionnaire_id) REFERENCES reception.questionnaire (tenant_id, id) ON DELETE RESTRICT,
                    CONSTRAINT fk_questionnaire_state_change FOREIGN KEY (tenant_id, questionnaire_id, last_change_number)
                        REFERENCES reception.questionnaire_change (tenant_id, questionnaire_id, change_number) ON DELETE RESTRICT
                );

                CREATE TABLE reception.questionnaire_link (
                    id uuid NOT NULL PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    questionnaire_id uuid NOT NULL,
                    link_number integer NOT NULL CONSTRAINT ck_questionnaire_link_number CHECK (link_number >= 1),
                    change_number integer NOT NULL,
                    change_kind text NOT NULL CONSTRAINT ck_questionnaire_link_change_kind CHECK (change_kind = 'linked'),
                    encounter_id uuid NOT NULL,
                    patient_id uuid NOT NULL,
                    linked_by uuid NOT NULL,
                    linked_at timestamptz NOT NULL DEFAULT now(),
                    request_id uuid NOT NULL,
                    CONSTRAINT ux_questionnaire_link_number UNIQUE (tenant_id, questionnaire_id, link_number),
                    CONSTRAINT ux_questionnaire_link_change UNIQUE (tenant_id, questionnaire_id, change_number),
                    CONSTRAINT ux_questionnaire_link_request UNIQUE (tenant_id, linked_by, request_id),
                    CONSTRAINT ux_questionnaire_link_tuple UNIQUE (tenant_id, id, questionnaire_id, encounter_id, patient_id),
                    CONSTRAINT fk_questionnaire_link_change FOREIGN KEY (tenant_id, questionnaire_id, change_number, change_kind)
                        REFERENCES reception.questionnaire_change (tenant_id, questionnaire_id, change_number, kind) ON DELETE RESTRICT,
                    CONSTRAINT fk_questionnaire_link_encounter FOREIGN KEY (tenant_id, encounter_id, patient_id)
                        REFERENCES reception.encounter (tenant_id, id, patient_id) ON DELETE RESTRICT
                );
                CREATE INDEX ix_questionnaire_link_encounter ON reception.questionnaire_link (tenant_id, encounter_id);
                CREATE INDEX ix_questionnaire_link_patient ON reception.questionnaire_link (tenant_id, patient_id);

                CREATE TABLE reception.questionnaire_unlink (
                    id uuid NOT NULL PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    link_id uuid NOT NULL,
                    questionnaire_id uuid NOT NULL,
                    encounter_id uuid NOT NULL,
                    patient_id uuid NOT NULL,
                    change_number integer NOT NULL,
                    change_kind text NOT NULL CONSTRAINT ck_questionnaire_unlink_change_kind CHECK (change_kind = 'unlinked'),
                    reason text NOT NULL CONSTRAINT ck_questionnaire_unlink_reason CHECK (char_length(reason) BETWEEN 1 AND 200 AND btrim(reason, ' ' || chr(12288)) <> '' AND reason !~ {{NoControl}}),
                    disposition text NOT NULL CONSTRAINT ck_questionnaire_unlink_disposition CHECK (disposition IN ('awaiting_relink','set_aside')),
                    unlinked_by uuid NOT NULL,
                    unlinked_at timestamptz NOT NULL DEFAULT now(),
                    request_id uuid NOT NULL,
                    CONSTRAINT ux_questionnaire_unlink_link UNIQUE (tenant_id, link_id),
                    CONSTRAINT ux_questionnaire_unlink_change UNIQUE (tenant_id, questionnaire_id, change_number),
                    CONSTRAINT ux_questionnaire_unlink_request UNIQUE (tenant_id, unlinked_by, request_id),
                    CONSTRAINT fk_questionnaire_unlink_link FOREIGN KEY (tenant_id, link_id, questionnaire_id, encounter_id, patient_id)
                        REFERENCES reception.questionnaire_link (tenant_id, id, questionnaire_id, encounter_id, patient_id) ON DELETE RESTRICT,
                    CONSTRAINT fk_questionnaire_unlink_change FOREIGN KEY (tenant_id, questionnaire_id, change_number, change_kind)
                        REFERENCES reception.questionnaire_change (tenant_id, questionnaire_id, change_number, kind) ON DELETE RESTRICT
                );

                CREATE TABLE reception.questionnaire_entry_version (
                    id uuid NOT NULL PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    questionnaire_id uuid NOT NULL,
                    version_number integer NOT NULL CONSTRAINT ck_questionnaire_entry_version_number CHECK (version_number >= 1),
                    previous_version_number integer NULL,
                    change_number integer NOT NULL,
                    change_kind text NOT NULL CONSTRAINT ck_questionnaire_entry_version_change_kind CHECK (change_kind = 'entry_saved'),
                    free_text text NULL CONSTRAINT ck_questionnaire_entry_version_free_text CHECK (free_text IS NULL OR (char_length(free_text) BETWEEN 1 AND 4000 AND free_text !~ {{NoControlExceptNewline}})),
                    -- 直した理由（16節の9の1）。確かめの後の直しで必須にするかはアプリが受付のロックの下で決める（表をまたぐので CHECK にできない）
                    correction_reason text NULL CONSTRAINT ck_questionnaire_entry_version_correction_reason CHECK (correction_reason IS NULL OR (char_length(correction_reason) BETWEEN 1 AND 200
                        AND btrim(correction_reason, ' ' || chr(12288)) <> '' AND correction_reason !~ {{NoControl}})),
                    entered_by uuid NOT NULL,
                    entered_at timestamptz NOT NULL DEFAULT now(),
                    request_id uuid NOT NULL,
                    CONSTRAINT ck_questionnaire_entry_version_chain CHECK ((version_number = 1 AND previous_version_number IS NULL)
                        OR (version_number > 1 AND previous_version_number IS NOT NULL AND previous_version_number = version_number - 1)),
                    CONSTRAINT ux_questionnaire_entry_version_number UNIQUE (tenant_id, questionnaire_id, version_number),
                    CONSTRAINT ux_questionnaire_entry_version_change UNIQUE (tenant_id, questionnaire_id, change_number),
                    CONSTRAINT ux_questionnaire_entry_version_request UNIQUE (tenant_id, entered_by, request_id),
                    CONSTRAINT ux_questionnaire_entry_version_tenant_id UNIQUE (tenant_id, id),
                    CONSTRAINT fk_questionnaire_entry_version_previous FOREIGN KEY (tenant_id, questionnaire_id, previous_version_number)
                        REFERENCES reception.questionnaire_entry_version (tenant_id, questionnaire_id, version_number) ON DELETE RESTRICT,
                    CONSTRAINT fk_questionnaire_entry_version_change FOREIGN KEY (tenant_id, questionnaire_id, change_number, change_kind)
                        REFERENCES reception.questionnaire_change (tenant_id, questionnaire_id, change_number, kind) ON DELETE RESTRICT
                );

                CREATE TABLE reception.questionnaire_answer (
                    id uuid NOT NULL PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    entry_version_id uuid NOT NULL,
                    item_id uuid NOT NULL,
                    item_kind text NOT NULL,
                    item_name text NOT NULL CONSTRAINT ck_questionnaire_answer_item_name CHECK (char_length(item_name) BETWEEN 1 AND 40 AND item_name !~ {{NoControl}}),
                    presence text NULL CONSTRAINT ck_questionnaire_answer_presence CHECK (presence IN ('yes','no','unknown')),
                    text text NULL CONSTRAINT ck_questionnaire_answer_text CHECK (text IS NULL OR (char_length(text) BETWEEN 1 AND 1000 AND text !~ {{NoControlExceptNewline}})),
                    CONSTRAINT ck_questionnaire_answer_shape CHECK ((item_kind = 'text' AND presence IS NULL AND text IS NOT NULL) OR (item_kind = 'presence' AND presence IS NOT NULL)),
                    CONSTRAINT ux_questionnaire_answer_item UNIQUE (tenant_id, entry_version_id, item_id),
                    CONSTRAINT fk_questionnaire_answer_version FOREIGN KEY (tenant_id, entry_version_id)
                        REFERENCES reception.questionnaire_entry_version (tenant_id, id) ON DELETE RESTRICT,
                    CONSTRAINT fk_questionnaire_answer_item FOREIGN KEY (tenant_id, item_id, item_kind)
                        REFERENCES reception.questionnaire_item (tenant_id, id, kind) ON DELETE RESTRICT
                );

                CREATE TABLE reception.questionnaire_image (
                    id uuid NOT NULL PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    questionnaire_id uuid NOT NULL,
                    change_number integer NOT NULL,
                    change_kind text NOT NULL CONSTRAINT ck_questionnaire_image_change_kind CHECK (change_kind = 'image_attached'),
                    kind text NOT NULL CONSTRAINT ck_questionnaire_image_kind CHECK (kind IN ('questionnaire','brought_document')),
                    media_type text NOT NULL CONSTRAINT ck_questionnaire_image_media_type CHECK (media_type IN ('image/jpeg','image/png')),
                    byte_size integer NOT NULL CONSTRAINT ck_questionnaire_image_byte_size CHECK (byte_size BETWEEN 1 AND 5242880),
                    width integer NOT NULL,
                    height integer NOT NULL,
                    orientation smallint NOT NULL CONSTRAINT ck_questionnaire_image_orientation CHECK (orientation BETWEEN 1 AND 8),
                    sha256 bytea NOT NULL CONSTRAINT ck_questionnaire_image_sha256 CHECK (octet_length(sha256) = 32),
                    original_sha256 bytea NOT NULL CONSTRAINT ck_questionnaire_image_original_sha256 CHECK (octet_length(original_sha256) = 32),
                    transferred_from_image_id uuid NULL,
                    transferred_from_reason text NULL CONSTRAINT ck_questionnaire_image_transferred_reason CHECK (transferred_from_reason IS NULL OR transferred_from_reason = 'wrong_patient'),
                    attached_by uuid NOT NULL,
                    attached_at timestamptz NOT NULL DEFAULT now(),
                    request_id uuid NOT NULL,
                    CONSTRAINT ck_questionnaire_image_dimensions CHECK (width BETWEEN 1 AND 10000 AND height BETWEEN 1 AND 10000 AND width::bigint * height <= 30000000),
                    CONSTRAINT ck_questionnaire_image_transferred_pair CHECK ((transferred_from_image_id IS NULL) = (transferred_from_reason IS NULL)),
                    CONSTRAINT ux_questionnaire_image_change UNIQUE (tenant_id, questionnaire_id, change_number),
                    CONSTRAINT ux_questionnaire_image_request UNIQUE (tenant_id, attached_by, request_id),
                    CONSTRAINT ux_questionnaire_image_questionnaire_sha UNIQUE (tenant_id, id, questionnaire_id, sha256),
                    CONSTRAINT ux_questionnaire_image_size_sha UNIQUE (tenant_id, id, byte_size, sha256),
                    CONSTRAINT ux_questionnaire_image_tenant_id UNIQUE (tenant_id, id),
                    CONSTRAINT fk_questionnaire_image_change FOREIGN KEY (tenant_id, questionnaire_id, change_number, change_kind)
                        REFERENCES reception.questionnaire_change (tenant_id, questionnaire_id, change_number, kind) ON DELETE RESTRICT
                );
                CREATE UNIQUE INDEX ux_questionnaire_image_transferred_from ON reception.questionnaire_image (tenant_id, transferred_from_image_id) WHERE transferred_from_image_id IS NOT NULL;

                CREATE TABLE reception.questionnaire_image_content (
                    tenant_id uuid NOT NULL,
                    image_id uuid NOT NULL,
                    byte_size integer NOT NULL,
                    sha256 bytea NOT NULL,
                    content bytea NOT NULL,
                    CONSTRAINT pk_questionnaire_image_content PRIMARY KEY (tenant_id, image_id),
                    CONSTRAINT ck_questionnaire_image_content_size CHECK (octet_length(content) = byte_size),
                    CONSTRAINT ck_questionnaire_image_content_sha256 CHECK (sha256(content) = sha256),
                    CONSTRAINT fk_questionnaire_image_content_image FOREIGN KEY (tenant_id, image_id, byte_size, sha256)
                        REFERENCES reception.questionnaire_image (tenant_id, id, byte_size, sha256) ON DELETE RESTRICT
                );
                ALTER TABLE reception.questionnaire_image_content ALTER COLUMN content SET STORAGE EXTERNAL;
                ALTER TABLE reception.questionnaire_image ADD CONSTRAINT fk_questionnaire_image_content FOREIGN KEY (tenant_id, id)
                    REFERENCES reception.questionnaire_image_content (tenant_id, image_id) DEFERRABLE INITIALLY DEFERRED;

                CREATE TABLE reception.questionnaire_image_removal (
                    id uuid NOT NULL PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    image_id uuid NOT NULL,
                    questionnaire_id uuid NOT NULL,
                    image_sha256 bytea NOT NULL,
                    change_number integer NOT NULL,
                    change_kind text NOT NULL CONSTRAINT ck_questionnaire_image_removal_change_kind CHECK (change_kind = 'image_removed'),
                    reason_kind text NOT NULL CONSTRAINT ck_questionnaire_image_removal_reason_kind CHECK (reason_kind IN ('wrong_patient','unreadable','duplicate','other')),
                    reason text NULL CONSTRAINT ck_questionnaire_image_removal_reason CHECK (reason IS NULL OR (char_length(reason) BETWEEN 1 AND 200 AND btrim(reason, ' ' || chr(12288)) <> '' AND reason !~ {{NoControl}})),
                    disposition text NULL,
                    removed_by uuid NOT NULL,
                    removed_at timestamptz NOT NULL DEFAULT now(),
                    request_id uuid NOT NULL,
                    CONSTRAINT ck_questionnaire_image_removal_other CHECK (reason_kind <> 'other' OR reason IS NOT NULL),
                    CONSTRAINT ck_questionnaire_image_removal_disposition CHECK ((reason_kind = 'wrong_patient' AND disposition IS NOT NULL AND disposition IN ('awaiting_transfer','set_aside'))
                        OR (reason_kind <> 'wrong_patient' AND disposition IS NULL)),
                    CONSTRAINT ux_questionnaire_image_removal_image UNIQUE (tenant_id, image_id),
                    CONSTRAINT ux_questionnaire_image_removal_change UNIQUE (tenant_id, questionnaire_id, change_number),
                    CONSTRAINT ux_questionnaire_image_removal_request UNIQUE (tenant_id, removed_by, request_id),
                    CONSTRAINT ux_questionnaire_image_removal_transfer_source UNIQUE (tenant_id, image_id, reason_kind, image_sha256),
                    CONSTRAINT fk_questionnaire_image_removal_image FOREIGN KEY (tenant_id, image_id, questionnaire_id, image_sha256)
                        REFERENCES reception.questionnaire_image (tenant_id, id, questionnaire_id, sha256) ON DELETE RESTRICT,
                    CONSTRAINT fk_questionnaire_image_removal_change FOREIGN KEY (tenant_id, questionnaire_id, change_number, change_kind)
                        REFERENCES reception.questionnaire_change (tenant_id, questionnaire_id, change_number, kind) ON DELETE RESTRICT
                );
                ALTER TABLE reception.questionnaire_image ADD CONSTRAINT fk_questionnaire_image_transferred_from
                    FOREIGN KEY (tenant_id, transferred_from_image_id, transferred_from_reason, sha256)
                    REFERENCES reception.questionnaire_image_removal (tenant_id, image_id, reason_kind, image_sha256) ON DELETE RESTRICT;

                CREATE TABLE reception.questionnaire_confirmation (
                    id uuid NOT NULL PRIMARY KEY,
                    tenant_id uuid NOT NULL,
                    questionnaire_id uuid NOT NULL,
                    link_id uuid NOT NULL,
                    encounter_id uuid NOT NULL,
                    patient_id uuid NOT NULL,
                    confirmed_through_change_number integer NOT NULL,
                    confirmed_profession text NOT NULL CONSTRAINT ck_questionnaire_confirmation_profession CHECK (confirmed_profession IN ('nurse','clerk','physician')),
                    confirmed_by uuid NOT NULL,
                    confirmed_at timestamptz NOT NULL DEFAULT now(),
                    request_id uuid NOT NULL,
                    CONSTRAINT ux_questionnaire_confirmation_request UNIQUE (tenant_id, confirmed_by, request_id),
                    CONSTRAINT fk_questionnaire_confirmation_link FOREIGN KEY (tenant_id, link_id, questionnaire_id, encounter_id, patient_id)
                        REFERENCES reception.questionnaire_link (tenant_id, id, questionnaire_id, encounter_id, patient_id) ON DELETE RESTRICT,
                    CONSTRAINT fk_questionnaire_confirmation_change FOREIGN KEY (tenant_id, questionnaire_id, confirmed_through_change_number)
                        REFERENCES reception.questionnaire_change (tenant_id, questionnaire_id, change_number) ON DELETE RESTRICT
                );

                -- 書き換えさせない列（項目の一覧）。答えの形を変えるときは新しい項目を作る（5.1）。
                CREATE FUNCTION reception.questionnaire_item_guard() RETURNS trigger LANGUAGE plpgsql AS $fn$
                BEGIN
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.id IS DISTINCT FROM OLD.id OR NEW.code IS DISTINCT FROM OLD.code
                       OR NEW.kind IS DISTINCT FROM OLD.kind OR NEW.standard_kind IS DISTINCT FROM OLD.standard_kind THEN
                        RAISE EXCEPTION 'questionnaire_item の守る列は書き換えられません' USING ERRCODE = 'ZR001';
                    END IF;
                    RETURN NEW;
                END
                $fn$;
                CREATE TRIGGER questionnaire_item_guard BEFORE UPDATE ON reception.questionnaire_item FOR EACH ROW EXECUTE FUNCTION reception.questionnaire_item_guard();

                -- 今の変更の番号は1つずつ進めるだけ（5.2）。
                CREATE FUNCTION reception.questionnaire_state_guard() RETURNS trigger LANGUAGE plpgsql AS $fn$
                BEGIN
                    IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.questionnaire_id IS DISTINCT FROM OLD.questionnaire_id
                       OR NEW.last_change_number IS DISTINCT FROM OLD.last_change_number + 1 THEN
                        RAISE EXCEPTION 'questionnaire_state は変更の番号を1つ進める書き換えだけを受けます' USING ERRCODE = 'ZR001';
                    END IF;
                    RETURN NEW;
                END
                $fn$;
                CREATE TRIGGER questionnaire_state_guard BEFORE UPDATE ON reception.questionnaire_state FOR EACH ROW EXECUTE FUNCTION reception.questionnaire_state_guard();

                -- 結び付けの番号の続き方：1 は結び付けがないときだけ、N は N-1 が取り消されているときだけ（5.3）。
                CREATE FUNCTION reception.questionnaire_link_chain() RETURNS trigger LANGUAGE plpgsql AS $fn$
                BEGIN
                    IF NEW.link_number = 1 THEN
                        IF EXISTS (SELECT 1 FROM reception.questionnaire_link l WHERE l.tenant_id = NEW.tenant_id AND l.questionnaire_id = NEW.questionnaire_id) THEN
                            RAISE EXCEPTION '結び付けの番号が続いていません' USING ERRCODE = 'ZR001';
                        END IF;
                    ELSIF NOT EXISTS (
                        SELECT 1 FROM reception.questionnaire_link l
                        JOIN reception.questionnaire_unlink u ON u.tenant_id = l.tenant_id AND u.link_id = l.id
                        WHERE l.tenant_id = NEW.tenant_id AND l.questionnaire_id = NEW.questionnaire_id AND l.link_number = NEW.link_number - 1) THEN
                        RAISE EXCEPTION '前の結び付けが取り消されていません' USING ERRCODE = 'ZR001';
                    END IF;
                    RETURN NEW;
                END
                $fn$;
                CREATE TRIGGER questionnaire_link_chain BEFORE INSERT ON reception.questionnaire_link FOR EACH ROW EXECUTE FUNCTION reception.questionnaire_link_chain();

                -- 取消の変更の番号は、結び付けの変更の番号より後（5.3）。
                CREATE FUNCTION reception.questionnaire_unlink_order() RETURNS trigger LANGUAGE plpgsql AS $fn$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM reception.questionnaire_link l WHERE l.tenant_id = NEW.tenant_id AND l.id = NEW.link_id AND l.change_number < NEW.change_number) THEN
                        RAISE EXCEPTION '取消の変更の番号が結び付けより前です' USING ERRCODE = 'ZR001';
                    END IF;
                    RETURN NEW;
                END
                $fn$;
                CREATE TRIGGER questionnaire_unlink_order BEFORE INSERT ON reception.questionnaire_unlink FOR EACH ROW EXECUTE FUNCTION reception.questionnaire_unlink_order();

                -- 確かめは、取り消していない結び付けの、結び付けより後の番号だけを指す（5.6）。
                CREATE FUNCTION reception.questionnaire_confirmation_check() RETURNS trigger LANGUAGE plpgsql AS $fn$
                BEGIN
                    IF EXISTS (SELECT 1 FROM reception.questionnaire_unlink u WHERE u.tenant_id = NEW.tenant_id AND u.link_id = NEW.link_id)
                       OR NOT EXISTS (SELECT 1 FROM reception.questionnaire_link l WHERE l.tenant_id = NEW.tenant_id AND l.id = NEW.link_id
                                      AND l.change_number <= NEW.confirmed_through_change_number) THEN
                        RAISE EXCEPTION '確かめの結び付けか番号が正しくありません' USING ERRCODE = 'ZR001';
                    END IF;
                    RETURN NEW;
                END
                $fn$;
                CREATE TRIGGER questionnaire_confirmation_check BEFORE INSERT ON reception.questionnaire_confirmation FOR EACH ROW EXECUTE FUNCTION reception.questionnaire_confirmation_check();
                """);

            // 医療機関ごとの分離（tenant-isolation.md 4.2節）と、実行用の利用者の権限（5.0）。DELETE・TRUNCATE はどの表にも与えない。
            foreach (var table in Tables)
            {
                migrationBuilder.EnableTenantIsolation("reception", table);
                var update = table is "questionnaire_item" or "questionnaire_state" ? ", UPDATE" : "";
                migrationBuilder.Sql($"GRANT SELECT, INSERT{update} ON reception.{table} TO zero_app;");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE reception.questionnaire_image DROP CONSTRAINT fk_questionnaire_image_transferred_from;
                ALTER TABLE reception.questionnaire_image DROP CONSTRAINT fk_questionnaire_image_content;
                DROP TABLE reception.questionnaire_confirmation;
                DROP TABLE reception.questionnaire_image_removal;
                DROP TABLE reception.questionnaire_image_content;
                DROP TABLE reception.questionnaire_image;
                DROP TABLE reception.questionnaire_answer;
                DROP TABLE reception.questionnaire_entry_version;
                DROP TABLE reception.questionnaire_unlink;
                DROP TABLE reception.questionnaire_link;
                DROP TABLE reception.questionnaire_state;
                DROP TABLE reception.questionnaire_change;
                DROP TABLE reception.questionnaire;
                DROP TABLE reception.questionnaire_item_change;
                DROP TABLE reception.questionnaire_item;
                DROP FUNCTION reception.questionnaire_item_guard();
                DROP FUNCTION reception.questionnaire_state_guard();
                DROP FUNCTION reception.questionnaire_link_chain();
                DROP FUNCTION reception.questionnaire_unlink_order();
                DROP FUNCTION reception.questionnaire_confirmation_check();
                """);
        }
    }
}
