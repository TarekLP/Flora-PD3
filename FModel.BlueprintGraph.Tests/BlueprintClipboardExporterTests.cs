using System;
using System.Linq;
using System.Text.RegularExpressions;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Objects.UObject;
using FModel.BlueprintGraph.Engine;
using FModel.BlueprintGraph.Export;
using FModel.BlueprintGraph.Nodes;
using Xunit;
using static FModel.BlueprintGraph.Engine.EngineBPData;
using static FModel.BlueprintGraph.Engine.EngineEnums;
using static FModel.BlueprintGraph.Engine.Utils;

namespace FModel.BlueprintGraph.Tests;

public class BlueprintClipboardExporterTests
{
    private static readonly Regex NodeHeader = new(@"^Begin Object Class=(?<class>\S+) Name=""(?<name>[^""]+)""\r?$", RegexOptions.Multiline);

    private static PropertyData MakeProperty(string name, string owner, string type, string inner = "None", string className = "None")
    {
        return new PropertyData(name, owner, type, EPropertyFlags.None, className, inner, "None", "None", "", "");
    }

    [Fact]
    public void ExportsCustomEventAndConnectedCall()
    {
        var graph = new BPGraph();
        var amountPin = new GraphPin("Amount", EEdGraphPinDirection.EGPD_Output, MakePinType(PinType.Float));
        var customEvent = new K2Node_Event("MyEvent", [amountPin], null);
        var call = new K2Node_CallFunction("PrintString", "/Script/Engine.KismetSystemLibrary",
            [new GraphPin("InString", EEdGraphPinDirection.EGPD_Input, MakePinType(PinType.String))], null!, false);
        graph.AddNode(customEvent);
        graph.AddNode(call);
        Connect(customEvent.ExecOutPin, call.ExecPin);
        Connect(amountPin, call.Input.First(o => o.PinName == "InString"));

        var text = BlueprintClipboardExporter.Export(graph, null, new BlueprintClipboardOptions
        {
            BlueprintClassPath = "/Game/Blueprints/BP_Test.BP_Test_C",
            ParentClassPath = "/Script/Engine.Actor",
            FunctionName = "MyEvent",
        });

        Assert.True(text.Contains("Begin Object Class=/Script/BlueprintGraph.K2Node_CustomEvent Name=\"K2Node_CustomEvent_0\""), text);
        Assert.True(text.Contains("CustomFunctionName=\"MyEvent\""), text);
        Assert.True(text.Contains("NodeGuid="), text);

        // parameter is emitted as a user defined pin with the exact UE text format
        Assert.True(text.Contains(
            "CustomProperties UserDefinedPin (PinName=\"Amount\",PinType=(PinCategory=\"real\",PinSubCategory=\"float\"),DesiredPinDirection=EGPD_Output)"), text);
        Assert.True(!text.Contains("UserDefinedPin (PinName=\"OutputDelegate\""), text);

        // custom event delegate output pin
        Assert.True(text.Contains("PinName=\"OutputDelegate\""), text);
        Assert.True(text.Contains("PinType.PinCategory=\"delegate\""), text);
        Assert.True(text.Contains("Direction=\"EGPD_Output\""), text);
        Assert.True(text.Contains("PinType.PinSubCategoryMemberReference=(MemberParent=BlueprintGeneratedClass'\"/Game/Blueprints/BP_Test.BP_Test_C\"',MemberName=\"MyEvent\",MemberGuid="), text);
        Assert.True(!text.Contains("FriendlyName=\"Output Delegate\""), text);
        // DefaultObject is an FString property in pin text; UE rejects an unquoted value and aborts pin import
        Assert.DoesNotContain("DefaultObject=None", text);
        Assert.DoesNotContain("DefaultObject=", text);

        // call function reference and pure flag
        Assert.True(text.Contains("Begin Object Class=/Script/BlueprintGraph.K2Node_CallFunction Name=\"K2Node_CallFunction_0\""), text);
        Assert.True(text.Contains("FunctionReference=(MemberParent=Class'\"/Script/Engine.KismetSystemLibrary\"',MemberName=\"PrintString\")"), text);
        Assert.True(!text.Contains("bDefaultsToPureFunc=True"), text);

        // links are collected symmetrically and reference the exported node names and pin ids
        var names = NodeHeader.Matches(text).Select(m => m.Groups["name"].Value).ToList();
        Assert.Equal(["K2Node_CustomEvent_0", "K2Node_CallFunction_0"], names);
        var links = Regex.Matches(text, @"LinkedTo=\((?<links>[^)]*)\)").Select(m => m.Groups["links"].Value).ToList();
        Assert.Equal(4, links.Count); // both ends of the two connections
        Assert.Contains(links, l => l.Contains("K2Node_CallFunction_0 "));
        Assert.Contains(links, l => l.Contains("K2Node_CustomEvent_0 "));
    }

    [Fact]
    public void DropsLinksOutsideSelection()
    {
        var graph = new BPGraph();
        var eventNode = new K2Node_Event("MyEvent", [], null);
        var first = new K2Node_CallFunction("First", "", [], null!, false);
        var second = new K2Node_CallFunction("Second", "", [], null!, false);
        graph.AddNode(eventNode);
        graph.AddNode(first);
        graph.AddNode(second);
        Connect(eventNode.ExecOutPin, first.ExecPin);
        Connect(first.ExecOutPin, second.ExecPin);

        var text = BlueprintClipboardExporter.Export(graph, [first]);

        Assert.Single(NodeHeader.Matches(text));
        Assert.Contains("Name=\"K2Node_CallFunction_0\"", text);
        Assert.DoesNotContain("LinkedTo=", text);
    }

    [Fact]
    public void ExportsFunctionEntryLocalsAndResultPins()
    {
        var graph = new BPGraph();
        var local = MakeProperty("Counter", "/Game/BP.BP_C:MyFunc", "IntProperty");
        var entry = new K2Node_FunctionEntry("MyFunc",
            [new GraphPin("Value", EEdGraphPinDirection.EGPD_Output, MakePinType(PinType.Int))],
            null, 201457664, [local]);
        var result = new K2Node_FunctionResult(
            [new GraphPin("Result", EEdGraphPinDirection.EGPD_Input, MakePinType(PinType.String))],
            null!);
        graph.AddNode(entry);
        graph.AddNode(result);

        var text = BlueprintClipboardExporter.Export(graph, null, new BlueprintClipboardOptions { FunctionName = "MyFunc" });

        Assert.Contains("FunctionReference=(MemberName=\"MyFunc\")", text);
        Assert.Contains("bIsEditable=True", text);
        Assert.Contains("ExtraFlags=201457664", text);
        Assert.Contains("LocalVariables(0)=(VarName=\"Counter\",VarGuid=", text);
        Assert.Contains("VarType=(PinCategory=\"int\")", text);
        Assert.Contains("PropertyFlags=", text);
        Assert.Contains("CustomProperties UserDefinedPin (PinName=\"Value\",PinType=(PinCategory=\"int\"),DesiredPinDirection=EGPD_Output)", text);
        Assert.Contains("CustomProperties UserDefinedPin (PinName=\"Result\",PinType=(PinCategory=\"string\"),DesiredPinDirection=EGPD_Input)", text);
    }

    [Fact]
    public void ExportsVariableReferenceAndCastPinNames()
    {
        var graph = new BPGraph();
        var property = MakeProperty("Health", "/Game/Blueprints/BP_Test.BP_Test_C", "FloatProperty");
        var target = new GraphPin("self", EEdGraphPinDirection.EGPD_Input, MakePinType(PinType.Object));
        var get = new K2Node_VariableGet(property, "Health", target, null!);
        var set = new K2Node_VariableSet(property,
            new GraphPin("Health", EEdGraphPinDirection.EGPD_Input, property.PinType),
            new GraphPin("self", EEdGraphPinDirection.EGPD_Input, MakePinType(PinType.Object)), null!);
        var cast = new K2Node_DynamicCast(
            new GraphPin("Object", EEdGraphPinDirection.EGPD_Input, MakePinType(PinType.Object)),
            new GraphPin("AsObject", EEdGraphPinDirection.EGPD_Output, MakePinType(PinType.Object)),
            "/Script/Engine.Character", null!);
        graph.AddNode(get);
        graph.AddNode(set);
        graph.AddNode(cast);

        var text = BlueprintClipboardExporter.Export(graph, null, new BlueprintClipboardOptions
        {
            BlueprintClassPath = "/Game/Blueprints/BP_Test.BP_Test_C",
        });

        Assert.True(text.Contains("VariableReference=(MemberParent=BlueprintGeneratedClass'\"/Game/Blueprints/BP_Test.BP_Test_C\"',MemberName=\"Health\")"), text);
        Assert.True(text.Contains("PinName=\"AsCharacter\""), text);
        Assert.True(text.Contains("TargetType=Class'\"/Script/Engine.Character\"'"), text);
    }

    [Fact]
    public void PureCallEmitsBothPureFlagsAndMapValueType()
    {
        var graph = new BPGraph();
        var call = new K2Node_CallFunction("Add_IntInt", "/Script/Engine.KismetMathLibrary",
        [
            new GraphPin("A", EEdGraphPinDirection.EGPD_Input, MakePinType(PinType.Int)),
            new GraphPin("B", EEdGraphPinDirection.EGPD_Input, MakePinType(PinType.Int)),
            new GraphPin("ReturnValue", EEdGraphPinDirection.EGPD_Output, MakePinType(PinType.Int)),
        ], null!, true);
        var mapType = new GraphPinType
        {
            PinCategory = PinType.String,
            ContainerType = EPinContainerType.Map,
            PinSubCategory = PinType.Int,
            PinValueTypeSubCategoryObject = "None",
        };
        var local = new PropertyData("Lookup", "/Game/BP.BP_C:MyFunc", "MapProperty", EPropertyFlags.None,
            "None", "None", "StringProperty", "IntProperty", "", "");
        local.PinType = mapType;
        var entry = new K2Node_FunctionEntry("MyFunc", [], null, 0, [local]);
        graph.AddNode(entry);
        graph.AddNode(call);

        var text = BlueprintClipboardExporter.Export(graph, null, new BlueprintClipboardOptions { FunctionName = "MyFunc" });

        Assert.True(text.Contains("bIsPureFunc=True"), text);
        Assert.True(text.Contains("bDefaultsToPureFunc=True"), text);
        Assert.True(text.Contains("VarType=(PinCategory=\"string\",PinValueType=(TerminalCategory=\"int\"),ContainerType=Map)"), text);
    }

    [Fact]
    public void SkipsUnsupportedNodes()
    {
        var graph = new BPGraph();
        var knot = new BPNode("Knot", null);
        var call = new K2Node_CallFunction("Foo", "", [], null!, false);
        graph.AddNode(knot);
        graph.AddNode(call);

        var text = BlueprintClipboardExporter.Export(graph);

        Assert.Single(NodeHeader.Matches(text));
        Assert.Contains("K2Node_CallFunction_0", text);
        Assert.DoesNotContain("Knot", text);
    }
}
