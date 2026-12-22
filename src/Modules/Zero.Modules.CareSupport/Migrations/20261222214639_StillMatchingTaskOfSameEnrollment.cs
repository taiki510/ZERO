using Microsoft.EntityFrameworkCore.Migrations;
using Zero.Kernel.Data;

#nullable disable

namespace Zero.Modules.CareSupport.Migrations
{
    /// <summary>
    /// 台帳の「閉じた後も条件に当たり続けている」の列（still_matching_closed_task_id）が、同じ登録の作業だけを指すようにする
    /// （docs/specs/care-followup.md 5.2・6.4節、docs/specs/tenant-export.md 17.12。#1019）。
    /// 前の版の抽出は、登録し直した患者で前の登録の作業を指すことがあり、その医療機関の書き出し全体が取り込みの規則で拒まれた。
    /// </summary>
    public partial class StillMatchingTaskOfSameEnrollment : Migration
    {
        private static readonly string[] SameEnrollmentColumns = ["tenant_id", "enrollment_id", "id"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "ak_task_tenant_id_enrollment_id_id",
                schema: "care",
                table: "task",
                columns: SameEnrollmentColumns);

            // 古い外部キー（作業の ID だけを照らす）を先に外す。遅らせて照らす外部キーの照らしが残っていると、同じトランザクションの ALTER TABLE を PostgreSQL が拒むため。
            migrationBuilder.Sql("ALTER TABLE care.enrollment DROP CONSTRAINT fk_enrollment_still_matching_closed_task;");

            // 前の版が書いた、別の登録の作業を指す値だけを NULL にする。抽出が計算した印で、職員の記録ではない。
            // 有効な登録は次の抽出で拾い直される。終えた登録は抽出が触らず、トリガー enrollment_guard（ZC003）が所有者の UPDATE も拒むので、
            // この移行のトランザクションの中でだけトリガーを止め、同じ SQL の中で戻す。
            // 2つの表は FORCE ROW LEVEL SECURITY で所有者にも行が見えないので、両方の FORCE を外して流し、戻す。
            // 外部キーの追加も FORCE を外している間に行う：かかったままだと、既にある行の照らしにも行が見えず、違反した行を残したまま追加が通ってしまう
            // （UPDATE を外して確かめた）。外している間なら、直し残しがあれば追加が失敗し、移行全体が取り消される。
            // 取り込みは台帳を作業より先に入れるので、外部キーは前と同じく遅らせて照らす（EF Core は遅らせる外部キーを作れない）。
            migrationBuilder.WithoutForcedRowSecurity("care", "task", """
                ALTER TABLE care.enrollment NO FORCE ROW LEVEL SECURITY;
                ALTER TABLE care.enrollment DISABLE TRIGGER enrollment_guard;
                UPDATE care.enrollment e SET still_matching_closed_task_id = NULL
                  FROM care.task t
                 WHERE t.tenant_id = e.tenant_id AND t.id = e.still_matching_closed_task_id AND t.enrollment_id <> e.id;
                ALTER TABLE care.enrollment ENABLE TRIGGER enrollment_guard;
                ALTER TABLE care.enrollment ADD CONSTRAINT fk_enrollment_still_matching_closed_task FOREIGN KEY (tenant_id, id, still_matching_closed_task_id)
                  REFERENCES care.task (tenant_id, enrollment_id, id) DEFERRABLE INITIALLY DEFERRED;
                ALTER TABLE care.enrollment FORCE ROW LEVEL SECURITY;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // NULL にした値は戻さない（前の版の抽出がもう一度計算する）。
            migrationBuilder.Sql("ALTER TABLE care.enrollment DROP CONSTRAINT fk_enrollment_still_matching_closed_task;");
            migrationBuilder.Sql(
                "ALTER TABLE care.enrollment ADD CONSTRAINT fk_enrollment_still_matching_closed_task FOREIGN KEY (tenant_id, still_matching_closed_task_id) " +
                "REFERENCES care.task (tenant_id, id) DEFERRABLE INITIALLY DEFERRED;");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_task_tenant_id_enrollment_id_id",
                schema: "care",
                table: "task");
        }
    }
}
