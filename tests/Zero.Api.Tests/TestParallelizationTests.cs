using System.Reflection;
using Xunit.Sdk;
using Xunit.v3;

namespace Zero.Api.Tests;

/// <summary>
/// 試験の同時実行の設定（<see cref="TestParallelization"/>、#380）の付け忘れを落とす。
/// クラスの中の試験も並行に動かすので、状態を共有する試験クラスは、並行から外す印がなければならない。
/// </summary>
public sealed class TestParallelizationTests
{
    [Fact]
    public void Issue380_the_assembly_runs_tests_within_a_class_in_parallel()
    {
        var attribute = typeof(TestParallelizationTests).Assembly.GetCustomAttribute<ParallelizationAttribute>();

        Assert.NotNull(attribute);
        Assert.Equal(ParallelMode.All, attribute.GetMode());
        Assert.Equal(TestParallelization.MaxThreads, attribute.GetMaxThreads());
    }

    [Fact]
    public void Issue380_test_classes_that_share_state_are_kept_out_of_parallel_runs()
    {
        var assembly = typeof(TestParallelizationTests).Assembly;
        var testClasses = assembly.GetTypes().Where(IsTestClass).ToList();

        // 調べる対象が空になって素通りしないこと（状態を共有するクラスは今いくつもある）
        Assert.Contains(testClasses, SharesState);
        Assert.Empty(Violations(testClasses, assembly));
    }

    [Fact]
    public void Issue380_the_check_catches_a_shared_fixture_class_without_the_mark_and_a_collection_that_allows_parallel_runs()
    {
        // わざと違反するクラス（試験の印を持たないので、試験としては動かない）で、確かめが落ちることを確かめる
        var assembly = typeof(TestParallelizationTests).Assembly;

        Assert.Equal(
            [nameof(UnmarkedSharedFixture), nameof(InParallelCollection)],
            Violations([typeof(UnmarkedSharedFixture), typeof(InParallelCollection), typeof(MarkedSharedFixture), typeof(InSerialCollection), typeof(NoSharedState)], assembly)
                .Select(type => type.Name));
    }

    /// <summary>状態を共有するのに並行から外れていないクラス。</summary>
    internal static IReadOnlyList<Type> Violations(IEnumerable<Type> classes, Assembly assembly)
    {
        var serialCollections = assembly.GetTypes()
            .Select(type => type.GetCustomAttribute<CollectionDefinitionAttribute>())
            .Where(definition => definition is { DisableParallelization: true, Name: not null })
            .Select(definition => definition!.Name!)
            .ToHashSet(StringComparer.Ordinal);

        return classes.Where(type => SharesState(type) && !IsKeptOutOfParallelRuns(type, serialCollections)).ToList();
    }

    /// <summary>
    /// 状態を共有する試験クラス：クラスの部品（<c>IClassFixture</c>）か、集まり（<c>[Collection]</c>）を使うもの。
    /// 集まりは、部品の共有か、並行させないためのもので、どちらもクラスの中で並行に動くと崩れうる。
    /// </summary>
    private static bool SharesState(Type type) =>
        type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IClassFixture<>))
        || type.GetCustomAttribute<CollectionAttribute>(inherit: true) is not null;

    private static bool IsKeptOutOfParallelRuns(Type type, HashSet<string> serialCollections)
    {
        if (type.GetCustomAttribute<CollectionAttribute>(inherit: true) is { } collection)
        {
            // 集まりは名前か型で指定する。型で指定したときは、型の名前が集まりの名前になる（定義の型に名前の属性を付ける）。
            var name = collection.Name ?? collection.Type?.Name;
            return name is not null && serialCollections.Contains(name);
        }

        return type.GetCustomAttribute<TestClassAttribute>(inherit: true) is { DisableParallelization: true };
    }

    private static bool IsTestClass(Type type) =>
        type is { IsClass: true, IsAbstract: false }
        && type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Any(method => method.GetCustomAttribute<FactAttribute>(inherit: true) is not null);

    // ---- わざと違反する（または満たす）見本。試験の印を持たないので、試験としては動かない ----

    private sealed class UnmarkedSharedFixture : IClassFixture<ZeroApiFactory>;

    [TestClass(DisableParallelization = true)]
    private sealed class MarkedSharedFixture : IClassFixture<ZeroApiFactory>;

    [Collection(nameof(ParallelCollectionForCheck))]
    private sealed class InParallelCollection;

    [Collection(nameof(SerialCollectionForCheck))]
    private sealed class InSerialCollection : IClassFixture<ZeroApiFactory>;

    private sealed class NoSharedState;
}

/// <summary>確かめの見本の集まり（並行を許す）。試験のクラスを持たない。</summary>
[CollectionDefinition(nameof(ParallelCollectionForCheck))]
public sealed class ParallelCollectionForCheck;

/// <summary>確かめの見本の集まり（並行させない）。試験のクラスを持たない。</summary>
[CollectionDefinition(nameof(SerialCollectionForCheck), DisableParallelization = true)]
public sealed class SerialCollectionForCheck;
