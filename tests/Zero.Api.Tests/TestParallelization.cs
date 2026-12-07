using Xunit.Sdk;
using Xunit.v3;

// 試験の同時実行の設定（#380）。理由と測った値は下の TestParallelization の説明を読む。
[assembly: Parallelization(Mode = ParallelMode.All, MaxThreads = Zero.Api.Tests.TestParallelization.MaxThreads)]

namespace Zero.Api.Tests;

/// <summary>
/// 試験の同時実行の設定（#380）。試験クラスの中の試験も、ほかの試験と並行に動かす（xUnit v3 の <see cref="ParallelMode.All"/>）。
/// </summary>
/// <remarks>
/// <para>
/// 既定（<see cref="ParallelMode.Collections"/>）では、同じクラスの試験は1件ずつ順に動く。いちばん大きいクラス
/// （Authorization.OperationTableTests、222件）だけで全件の時間のほとんどを占め、ほかの試験がとうに終わっても、そのクラスの列が
/// 終わるまで全体が終わらなかった（#380 の計測）。試験はクラスに足されるほど、その列が伸びる。
/// 試験は1件ごとにアプリとDB（ひな形の複製）を作るので、同じクラスの試験どうしも状態を共有しない。
/// </para>
/// <para>
/// 状態を共有するもの（クラスの部品 <c>IClassFixture</c> で1つのアプリ・DBを使い回すクラス、サーバー全体を変える集まり）は、
/// クラスに <c>[TestClass(DisableParallelization = true)]</c>、集まりの定義に <c>DisableParallelization = true</c> を付け、
/// ほかの試験と重ねずに順に動かす。付け忘れは <see cref="TestParallelizationTests"/> が落とす。
/// </para>
/// <para>
/// 同時に動かす数（<see cref="MaxThreads"/>）は、CPU の数でなく固定の値にする。試験は待ち（DB の応答、ログインの最低応答時間）が
/// 多いので、CPU が8つの端末でも8より多く動かしてよい。上限は DB の接続の数で決まる。増やすときは接続の数を測ってから増やす。
/// </para>
/// <para>
/// 接続の数（#398 の計測。16件同時、全件、0.3秒ごとに pg_stat_activity を数えた）：始めの30秒（ひな形を作る間に、空のDBに移行を
/// 当てる試験が重なる）に最大98本（管理用 49・移行用 33・実行用 16）で、既定の max_connections（100。管理用でない利用者は97本まで）に
/// 届いて、試験が1件 remaining connection slots are reserved … で落ちた（CI の 2026-12-06 の main と同じ落ち方）。その後は最大84本、
/// ふだんは10〜40本。ほとんどは使っていない接続で、試験1件あたり、接続の使い回し（プール）に残る接続が管理用・移行用・実行用で
/// 合わせて5〜6本ある。そのため CI のDBは max_connections を300に、作業コピーどうしで共有する開発用DBは500にしている
/// （.github/workflows/ci.yml・deploy/compose.yaml）。<see cref="MaxThreads"/> を増やすときは、この比で山も増えると見込んで測る。
/// </para>
/// </remarks>
internal static class TestParallelization
{
    /// <summary>同時に動かす試験の数。決め方は上の説明と #380 の PR の計測。</summary>
    public const int MaxThreads = 16;
}
