using System.Text.Json;
using AzureEventGridSimulator.Domain.Entities;
using AzureEventGridSimulator.Domain.Filtering;
using AzureEventGridSimulator.Infrastructure.Settings;
using AzureEventGridSimulator.Tests.UnitTests.Common;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Shouldly;
using Xunit;
using OperatorType = AzureEventGridSimulator.Infrastructure.Settings.AdvancedFilterSetting.AdvancedFilterOperatorType;

namespace AzureEventGridSimulator.Tests.UnitTests.Fuzzing;

/// <summary>
///     An advanced filter's key and values, and the data of an event to try it on.
/// </summary>
public sealed record FilterCase(string Key, object[] Values, string DataJson, bool FilterOnArrays)
{
    public bool Accepts(OperatorType operatorType)
    {
        var filter = new FilterSetting
        {
            EnableAdvancedFilteringOnArrays = FilterOnArrays,
            AdvancedFilters =
            [
                new AdvancedFilterSetting
                {
                    OperatorType = operatorType,
                    Key = Key,
                    Value = Values.FirstOrDefault(),
                    Values = Values,
                },
            ],
        };

        using var data = JsonDocument.Parse(DataJson);
        return filter.AcceptsEvent(
            TestHelpers.CreateSimulatorEventFromEventGrid(data: data.RootElement)
        );
    }

    // What FsCheck prints for a failing case
    public override string ToString()
    {
        return $"{Key} against [{string.Join(", ", Values)}] (arrays: {FilterOnArrays}), data: {DataJson}";
    }
}

/// <summary>
///     Event data is up to the publisher, so a filter can meet any JSON at all. An exception from
///     one would fail the publish request.
/// </summary>
[Trait("Category", "unit")]
[Properties(Arbitrary = [typeof(EventFilterFuzzTests)], MaxTest = 1000, QuietOnSuccess = true)]
public class EventFilterFuzzTests
{
    public static Arbitrary<FilterCase> FilterCases()
    {
        var filterValue = Gen.Elements<object>(
            "",
            "a",
            "A7",
            "é",
            "true",
            "1",
            "1e3",
            true,
            false,
            0,
            1000L,
            -0.5,
            double.NaN,
            new object[] { 0, 1000 },
            new object[] { "low", "high" },
            new object[] { 1 }
        );

        var data =
            from value in PublishRequests.JsonValue(depth: 2)
            from wrap in Gen.Elements(
                "{0}",
                "{{\"a\":{0}}}",
                "{{\"A\":{0}}}",
                "{{\"a\":{{\"b\":{0}}}}}"
            )
            select string.Format(System.Globalization.CultureInfo.InvariantCulture, wrap, value);

        return Arb.From(
            from key in Gen.Elements(
                "data",
                "data.a",
                "DATA.A",
                "data.a.b",
                "data.",
                "data..a",
                "id"
            )
            from values in filterValue.ListOf()
            from json in data.Where(CanBePublished)
            from filterOnArrays in Gen.Elements(true, false)
            select new FilterCase(key, [.. values.Take(4)], json, filterOnArrays)
        );
    }

    [Property]
    public void GivenAnyEventData_WhenFiltered_ThenNoOperatorThrows(FilterCase filterCase)
    {
        foreach (var operatorType in Enum.GetValues<OperatorType>())
        {
            Should.NotThrow(() => filterCase.Accepts(operatorType), operatorType.ToString());
        }
    }

    [Property]
    public void GivenAnyEventData_WhenFiltered_ThenAnOperatorAndItsNegationNeverBothMatch(
        FilterCase filterCase
    )
    {
        (OperatorType Operator, OperatorType Negation)[] pairs =
        [
            (OperatorType.NumberIn, OperatorType.NumberNotIn),
            (OperatorType.NumberInRange, OperatorType.NumberNotInRange),
            (OperatorType.StringIn, OperatorType.StringNotIn),
            (OperatorType.StringContains, OperatorType.StringNotContains),
            (OperatorType.StringBeginsWith, OperatorType.StringNotBeginsWith),
            (OperatorType.StringEndsWith, OperatorType.StringNotEndsWith),
        ];

        foreach (var (op, negation) in pairs)
        {
            (filterCase.Accepts(op) && filterCase.Accepts(negation)).ShouldBeFalse(op.ToString());
        }

        // Every key either has a value or doesn't, so exactly one of these matches
        filterCase
            .Accepts(OperatorType.IsNotNull)
            .ShouldBe(!filterCase.Accepts(OperatorType.IsNullOrUndefined));
    }

    /// <summary>
    ///     Whether the data could be part of an accepted event: text that isn't valid UTF-16 is
    ///     rejected before any filter sees it.
    /// </summary>
    private static bool CanBePublished(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            JsonSerializer.Serialize(document.RootElement);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }
}
