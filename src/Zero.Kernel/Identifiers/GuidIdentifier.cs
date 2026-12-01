using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Zero.Kernel.Identifiers;

/// <summary>
/// GUID を中身に持つ識別子の型（TenantId・UserId・StaffId・PatientId）に共通の形。
/// 構造体なので default と引数なしの構築子では空の GUID ができる。空の GUID は、構築子・DBとの変換・
/// JSON の変換・文字列からの変換のどこでも拒む（docs/specs/m2-modules.md 4節）。
/// </summary>
public interface IGuidIdentifier<TSelf>
    where TSelf : struct, IGuidIdentifier<TSelf>
{
    Guid Value { get; }

    /// <summary>空の GUID なら <see cref="ArgumentException"/>。</summary>
    static abstract TSelf From(Guid value);
}

/// <summary>識別子の型の共通の検査。</summary>
public static class GuidIdentifier
{
    /// <summary>空の GUID を拒む。</summary>
    public static Guid RequireNotEmpty(Guid value, string typeName) =>
        value == Guid.Empty ? throw new ArgumentException($"{typeName} に空の GUID は使えません。", nameof(value)) : value;

    /// <summary>外からの文字列を識別子に変える。GUID として読めないもの・空の GUID は失敗（形の不正として 400 にする）。</summary>
    public static bool TryParse<T>(string? text, out T result)
        where T : struct, IGuidIdentifier<T>
    {
        if (Guid.TryParse(text, out var guid) && guid != Guid.Empty)
        {
            result = T.From(guid);
            return true;
        }

        result = default;
        return false;
    }
}

/// <summary>
/// 識別子の型の JSON の変換。空の GUID・GUID でない値は読み込みで JsonException（入力の誤りとして 400）。
/// 書き出しでも空の GUID は例外にする（default のまま応答に出さない）。
/// </summary>
public sealed class GuidIdentifierJsonConverter<T> : JsonConverter<T>
    where T : struct, IGuidIdentifier<T>
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String || !GuidIdentifier.TryParse<T>(reader.GetString(), out var result))
        {
            throw new JsonException($"{typeof(T).Name} の形が正しくありません。");
        }

        return result;
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (value.Value == Guid.Empty)
        {
            throw new JsonException($"{typeof(T).Name} に空の GUID は使えません。");
        }

        writer.WriteStringValue(value.Value);
    }
}

/// <summary>
/// 識別子の型と DB の uuid の変換（EF Core の値の変換）。書き込みでも読み込みでも空の GUID は例外にする。
/// </summary>
public sealed class GuidIdentifierValueConverter<T> : ValueConverter<T, Guid>
    where T : struct, IGuidIdentifier<T>
{
    public GuidIdentifierValueConverter()
        : base(id => ToProvider(id), value => FromProvider(value))
    {
    }

    private static Guid ToProvider(T id) => GuidIdentifier.RequireNotEmpty(id.Value, typeof(T).Name);

    private static T FromProvider(Guid value) => T.From(value);
}
