using System.Collections.ObjectModel;
using DavidHome.Optimizely.JobLogger.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DavidHome.Optimizely.JobLogger.Tests;

[TestClass]
public sealed class SummaryTemplateTests
{
    [TestMethod]
    public void PropertiesNestedMembersNullAndMissingValuesAreSupported()
    {
        Assert.AreEqual("12, done, , ", SummaryTemplateRenderer.Render("{{ Count }}, {{Details.Name}}, {{Missing}}, {{Null}}", new
        {
            Count = 12,
            Details = new
            {
                Name = "done"
            },
            Null = (string?)null
        }));
    }

    [TestMethod]
    public void DictionariesAndReadOnlyDictionariesAreSupported()
    {
        var stats = new ReadOnlyDictionary<string, object?>(new Dictionary<string, object?> { ["Counts"] = new Dictionary<string, int> { ["Imported"] = 4 } });
        Assert.AreEqual("Imported 4", SummaryTemplateRenderer.Render("Imported {{Counts.Imported}}", stats));
    }

    [TestMethod]
    public void FieldsAndCustomToStringAreSupported()
    {
        Assert.AreEqual("custom value", SummaryTemplateRenderer.Render("{{Value}}", new FieldStatistics()));
    }

    [TestMethod]
    public void UnsupportedExpressionsAreLeftAsLiteralText()
    {
        Assert.AreEqual("{{GetValue()}} {{Count + 1}}", SummaryTemplateRenderer.Render("{{GetValue()}} {{Count + 1}}", new
        {
            Count = 1
        }));
    }

    [TestMethod]
    public void NullStatisticsRenderEmptyValues()
    {
        Assert.AreEqual("Processed ", SummaryTemplateRenderer.Render("Processed {{Count}}", null));
    }

    private sealed class FieldStatistics
    {
        public CustomValue Value = new();
    }

    private sealed class CustomValue
    {
        public override string ToString()
        {
            return "custom value";
        }
    }
}
