using System.Text.Json.Nodes;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 次回の目安（架空の連携元）の組み立てを、土台の違う試験（書き出し・取り込み）からも使えるようにする入口。中身は <see cref="Issue561Base"/> の1か所だけに置く。
/// ほかのリソースは <see cref="Issue562Resources"/> を使う。この型は作らない（静的な口だけ）。
/// </summary>
public abstract class Issue561Resources : Issue561Base
{
    public const string GuideDaysKey = GuideDays;

    public static JsonObject Guide(string id, int patient, DateOnly day, DateOnly target) => GuideResource(id, patient, day, target);
}
