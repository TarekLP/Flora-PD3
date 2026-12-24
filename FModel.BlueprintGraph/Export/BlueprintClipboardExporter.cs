using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using CUE4Parse.UE4.Kismet;
using CUE4Parse.UE4.Objects.UObject;
using FModel.BlueprintGraph.Engine;
using FModel.BlueprintGraph.Nodes;
using static FModel.BlueprintGraph.Engine.EngineBPData;
using static FModel.BlueprintGraph.Engine.EngineEnums;

namespace FModel.BlueprintGraph.Export
{
    /// <summary>Extra information about the blueprint a copied graph belongs to.</summary>
    public sealed class BlueprintClipboardOptions
    {
        /// <summary>Path of the generated class, e.g. <c>/Game/Blueprints/BP_Thing.BP_Thing_C</c>.</summary>
        public string? BlueprintClassPath;
        /// <summary>Path of the parent class of the generated class, e.g. <c>/Script/Engine.Actor</c>.</summary>
        public string? ParentClassPath;
        /// <summary>The function whose graph is being copied, used by entry/result nodes and local variables.</summary>
        public string? FunctionName;
    }

    /// <summary>
    /// Exports blueprint nodes as Unreal Engine's blueprint clipboard text (T3D), so the graph can be pasted
    /// straight into the Blueprint editor.
    /// </summary>
    public static class BlueprintClipboardExporter
    {
        private const int Indent = 3;

        public static string Export(BPGraph graph, IEnumerable<BPNode>? nodes = null, BlueprintClipboardOptions? options = null)
        {
            options ??= new BlueprintClipboardOptions();

            var selected = (nodes ?? graph.Nodes).Where(graph.Nodes.Contains).Distinct().ToList();
            if (selected.Count == 0)
                return string.Empty;

            var context = new ExportContext(options, graph);

            // unsupported nodes are left out; links to them are left out as well
            var infos = new List<NodeInfo>();
            var classCounters = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var node in selected)
            {
                var ueClass = GetUeClass(node);
                if (ueClass == null)
                    continue;

                var shortName = ueClass[(ueClass.IndexOf('.') + 1)..];
                classCounters.TryGetValue(shortName, out var index);
                classCounters[shortName] = index + 1;

                infos.Add(new NodeInfo(node, ueClass, $"{shortName}_{index}", context.AllocateNodeGuid()));
            }

            if (infos.Count == 0)
                return string.Empty;

            context.FunctionName = options.FunctionName ?? graph.Nodes.OfType<K2Node_FunctionEntry>()
                .Select(o => o.FunctionName).FirstOrDefault(o => !string.IsNullOrEmpty(o));

            var pinByPin = new Dictionary<GraphPin, PinInfo>();
            foreach (var info in infos)
                BuildPins(info, context, pinByPin);

            // collect links symmetrically and only between exported pins
            foreach (var info in infos)
            {
                foreach (var pinInfo in info.Pins)
                {
                    if (pinInfo.Pin == null)
                        continue;
                    foreach (var target in pinInfo.Pin.LinkedTo)
                    {
                        if (!pinByPin.TryGetValue(target, out var targetInfo))
                            continue;
                        if (!pinInfo.Links.Contains(targetInfo))
                            pinInfo.Links.Add(targetInfo);
                        if (!targetInfo.Links.Contains(pinInfo))
                            targetInfo.Links.Add(pinInfo);
                    }
                }
            }

            var sb = new StringBuilder();
            for (var i = 0; i < infos.Count; i++)
            {
                if (i > 0)
                    sb.AppendLine();
                WriteNode(sb, infos[i], context);
            }

            return sb.ToString();
        }

        private sealed class ExportContext
        {
            public readonly BlueprintClipboardOptions Options;
            public readonly BPGraph Graph;
            public string? FunctionName;
            private readonly HashSet<Guid> _usedNodeGuids = [];
            private readonly HashSet<Guid> _usedPinGuids = [];
            private readonly Dictionary<string, Guid> _localVarGuids = new(StringComparer.Ordinal);

            public ExportContext(BlueprintClipboardOptions options, BPGraph graph)
            {
                Options = options;
                Graph = graph;
                FunctionName = options.FunctionName;
            }

            public Guid AllocateNodeGuid()
            {
                var guid = Guid.NewGuid();
                while (!_usedNodeGuids.Add(guid))
                    guid = Guid.NewGuid();
                return guid;
            }

            public Guid AllocatePinGuid(GraphPin? pin)
            {
                var guid = pin != null && pin.Guid != Guid.Empty ? pin.Guid : Guid.NewGuid();
                if (!_usedPinGuids.Add(guid))
                {
                    do
                    {
                        guid = Guid.NewGuid();
                    } while (!_usedPinGuids.Add(guid));
                }
                return guid;
            }

            public Guid GetLocalVarGuid(string scope, string name)
            {
                var key = scope + "\0" + name;
                if (!_localVarGuids.TryGetValue(key, out var guid))
                {
                    guid = Guid.NewGuid();
                    _localVarGuids[key] = guid;
                }
                return guid;
            }
        }

        private sealed class NodeInfo
        {
            public readonly BPNode Node;
            public readonly string UeClass;
            public readonly string ObjectName;
            public readonly Guid NodeGuid;
            public readonly List<PinInfo> Pins = [];

            public NodeInfo(BPNode node, string ueClass, string objectName, Guid nodeGuid)
            {
                Node = node;
                UeClass = ueClass;
                ObjectName = objectName;
                NodeGuid = nodeGuid;
            }
        }

        private sealed class PinInfo
        {
            public NodeInfo Owner = null!;
            public GraphPin? Pin;
            public Guid Id;
            public string Name = "";
            public string? FriendlyName;
            public GraphPinType Type;
            public bool IsInput;
            public bool IsConnected;
            public string Value = "";
            public bool Hidden;
            public bool IsSynthetic;
            public string SubCategoryMemberReference = "()";
            public readonly List<PinInfo> Links = [];

            public bool IsExec => Type.PinCategory == PinType.exec;
            public bool IsDelegate => Type.PinCategory == PinType.Delegate;
            public bool HasLinks => Links.Count > 0 || IsConnected;
        }

        private static void BuildPins(NodeInfo info, ExportContext context, Dictionary<GraphPin, PinInfo> pinByPin)
        {
            var node = info.Node;

            // custom events have a delegate output pin that is not represented in the decompiled pin model
            if (IsCustomEventNode(node))
            {
                var bpPath = NormalizePath(context.Options.BlueprintClassPath);
                var parentRef = bpPath != null ? $"BlueprintGeneratedClass'\"{bpPath}\"'" : "None";
                info.Pins.Add(new PinInfo
                {
                    Owner = info,
                    Id = context.AllocatePinGuid(null),
                    Name = "OutputDelegate",
                    Type = new GraphPinType { PinCategory = PinType.Delegate },
                    IsInput = false,
                    IsSynthetic = true,
                    SubCategoryMemberReference =
                        $"(MemberParent={parentRef},MemberName={Quote(((K2Node_Event)node).FunctionName)},MemberGuid={Hex(info.NodeGuid)})",
                });
            }

            foreach (var pin in node.Input)
                Add(pin, true);
            foreach (var pin in node.Output)
                Add(pin, false);

            void Add(GraphPin pin, bool isInput)
            {
                var (name, friendly) = GetPinDisplay(node, pin);
                var pinInfo = new PinInfo
                {
                    Owner = info,
                    Pin = pin,
                    Id = context.AllocatePinGuid(pin),
                    Name = name,
                    FriendlyName = friendly,
                    Type = pin.PinType,
                    IsInput = isInput,
                    IsConnected = pin.IsConnected,
                    Value = pin.Value ?? "",
                    Hidden = pin.IsHidden,
                };

                if (node is K2Node_GetArrayItem getArray && pin == getArray.IndexPin && string.IsNullOrEmpty(pinInfo.Value))
                    pinInfo.Value = "1";

                info.Pins.Add(pinInfo);
                pinByPin[pin] = pinInfo;
            }
        }

        private static (string Name, string? FriendlyName) GetPinDisplay(BPNode node, GraphPin pin)
        {
            var originalName = pin.PinName ?? "";
            var name = originalName;
            var friendly = string.IsNullOrEmpty(pin.PinFriendlyName) ? null : pin.PinFriendlyName;

            switch (node)
            {
                case K2Node_DynamicCast cast:
                    if (pin == cast.AsObjectPin)
                        name = "As" + SanitizeIdentifier(cast.ClassName.Contains('.') ? cast.ClassName[(cast.ClassName.LastIndexOf('.') + 1)..] : cast.ClassName);
                    else if (pin == cast.ObjectPin)
                        name = node is K2Node_ClassDynamicCast ? "Class" : "Object";
                    break;

                case K2Node_VariableGet get when pin == get.TargetPin:
                    name = "self";
                    break;

                case K2Node_VariableSet set when set.HasContext && pin != set.ExecPin && pin != set.ExecOutPin && pin != set.ValuePin:
                    name = "self";
                    break;

                case K2Node_CallDelegate callDelegate when pin == callDelegate.DelegateData.ContextInputPin:
                case K2Node_AddDelegate addDelegate when pin == addDelegate.DelegateData.ContextInputPin:
                case K2Node_RemoveDelegate removeDelegate when pin == removeDelegate.DelegateData.ContextInputPin:
                case K2Node_ClearDelegate clearDelegate when pin == clearDelegate.DelegateData.ContextInputPin:
                    name = "self";
                    break;

                case K2Node_ExecutionSequence sequence when pin.IsOutput:
                {
                    var index = sequence.Output.IndexOf(pin);
                    if (index == 0)
                        name = "then";
                    break;
                }

                case K2Node_MacroInstance macro:
                    name = MapMacroPinName(macro.Name, originalName);
                    break;

                case K2Node_Timeline timeline:
                {
                    var track = timeline.TrackPins.FirstOrDefault(o => o.Pin == pin);
                    if (!string.IsNullOrEmpty(track.PropertyName))
                    {
                        name = track.PropertyName;
                        if (!string.IsNullOrEmpty(track.TrackName))
                            friendly = track.TrackName;
                    }
                    else
                    {
                        name = MapTimelinePinName(originalName);
                    }
                    break;
                }
            }

            if (name != originalName && (friendly == null || friendly == originalName || friendly == name))
                friendly = string.IsNullOrEmpty(originalName) ? null : originalName;
            if (string.IsNullOrEmpty(friendly) || friendly == name)
                friendly = null;
            return (name, friendly);
        }

        private static void WriteNode(StringBuilder sb, NodeInfo info, ExportContext context)
        {
            var node = info.Node;
            sb.Append("Begin Object Class=").Append(info.UeClass).Append(" Name=\"").Append(info.ObjectName).AppendLine("\"");

            var props = new List<(string Key, string Value)>
            {
                ("NodePosX", MathF.Round(node.X).ToString(CultureInfo.InvariantCulture)),
                ("NodePosY", MathF.Round(node.Y).ToString(CultureInfo.InvariantCulture)),
                ("NodeGuid", Hex(info.NodeGuid)),
            };

            WriteNodeProperties(props, node, context);

            foreach (var (key, value) in props)
                sb.Append(' ', Indent).Append(key).Append('=').AppendLine(value);

            if (node is K2Node_FunctionEntry entry && node is not K2Node_Event)
                WriteLocalVariables(sb, entry, context);

            foreach (var pin in info.Pins)
                WritePin(sb, pin, context);

            if (node is K2Node_FunctionEntry && node is not K2Node_Event || IsCustomEventNode(node) || node is K2Node_FunctionResult)
                WriteUserDefinedPins(sb, info, context);

            sb.AppendLine("End Object");
        }

        private static void WriteNodeProperties(List<(string Key, string Value)> props, BPNode node, ExportContext context)
        {
            var options = context.Options;

            switch (node)
            {
                case K2Node_InputKey inputKey:
                    props.Add(("InputKey", inputKey.KeyName));
                    break;

                case K2Node_InputAxisKey inputAxisKey:
                    props.Add(("InputAxisKey", inputAxisKey.AxisKeyName));
                    break;

                case K2Node_InputAxisEvent inputAxisEvent:
                    props.Add(("InputAxisName", Quote(inputAxisEvent.RawInputAxisName)));
                    break;

                case K2Node_InputAction inputAction:
                    props.Add(("InputActionName", Quote(inputAction.ActionName)));
                    break;

                case K2Node_EnhancedInputAction enhancedInputAction:
                {
                    var path = NormalizePath(enhancedInputAction.InputActionPath);
                    if (path != null)
                    {
                        var token = GetObjectRefToken(path, enhancedInputAction.InputActionClass);
                        props.Add(("InputAction", $"{token}'\"{path}\"'"));
                    }
                    else
                    {
                        props.Add(("InputAction", "None"));
                    }
                    break;
                }

                case K2Node_ComponentBoundEvent componentEvent:
                {
                    props.Add(("ComponentPropertyName", Quote(componentEvent.ComponentName)));
                    props.Add(("DelegatePropertyName", Quote(componentEvent.DelegateName)));
                    var componentClassPath = NormalizePath(componentEvent.ComponentClassPath);
                    if (componentClassPath != null)
                        props.Add(("DelegateOwnerClass", ClassRef(componentClassPath)));

                    if (componentEvent.DelegateProperty is { } delegateProperty &&
                        !string.IsNullOrEmpty(delegateProperty.DelegateSignatureFunction))
                    {
                        var signatureParent = NormalizePath(delegateProperty.DelegateSignatureObjectPath);
                        var memberParent = signatureParent != null
                            ? MakeMemberParentRef(signatureParent)
                            : "None";
                        props.Add(("EventReference",
                            $"(MemberParent={memberParent},MemberName={Quote(delegateProperty.DelegateSignatureFunction)})"));
                    }
                    props.Add(("CustomFunctionName", Quote(componentEvent.FunctionName)));
                    props.Add(("bInternalEvent", "True"));
                    break;
                }

                case K2Node_WidgetAnimationEvent widgetEvent:
                {
                    var functionName = widgetEvent.FunctionName;
                    if (string.IsNullOrEmpty(functionName))
                        functionName = $"WidgetAnimationEvt_{widgetEvent.AnimationPropertyName}_{widgetEvent.Name}";
                    props.Add(("CustomFunctionName", Quote(functionName)));
                    props.Add(("AnimationPropertyName", Quote(widgetEvent.AnimationPropertyName)));
                    props.Add(("Action", widgetEvent.Action == WidgetAnimationEventType.Started
                        ? "EWidgetAnimationEvent::Started"
                        : "EWidgetAnimationEvent::Finished"));
                    if (!string.IsNullOrEmpty(widgetEvent.UserTag) && widgetEvent.UserTag != "None")
                        props.Add(("UserTag", Quote(widgetEvent.UserTag)));
                    props.Add(("bInternalEvent", "True"));
                    break;
                }

                case K2Node_Event ev:
                {
                    if (IsOverrideEvent(ev))
                    {
                        var parent = NormalizePath(options.ParentClassPath) ?? "/Script/Engine.Actor";
                        props.Add(("EventReference", $"(MemberParent={ClassRef(parent)},MemberName={Quote(ev.FunctionName)})"));
                        props.Add(("bOverrideFunction", "True"));
                    }
                    else
                    {
                        props.Add(("CustomFunctionName", Quote(ev.FunctionName)));
                    }
                    break;
                }

                case K2Node_FunctionEntry entry:
                    props.Add(("FunctionReference", $"(MemberName={Quote(entry.FunctionName)})"));
                    props.Add(("bIsEditable", "True"));
                    props.Add(("ExtraFlags", entry.FunctionFlags.ToString(CultureInfo.InvariantCulture)));
                    break;

                case K2Node_FunctionResult:
                {
                    var functionName = !string.IsNullOrEmpty(context.FunctionName) ? context.FunctionName : options.FunctionName;
                    if (!string.IsNullOrEmpty(functionName))
                        props.Add(("FunctionReference", $"(MemberName={Quote(functionName)})"));
                    props.Add(("bIsEditable", "True"));
                    break;
                }

                case K2Node_CallArrayFunction arrayCall:
                    if (arrayCall.Pure)
                    {
                        props.Add(("bIsPureFunc", "True"));
                        props.Add(("bDefaultsToPureFunc", "True"));
                    }
                    props.Add(("FunctionReference", FunctionReference(arrayCall.FunctionName, arrayCall.OuterName, options)));
                    break;

                case K2Node_PromotableOperator promotable:
                {
                    var (name, outer) = GetPromotableFunction(promotable);
                    if (name != null)
                    {
                        props.Add(("bIsPureFunc", "True"));
                        props.Add(("bDefaultsToPureFunc", "True"));
                        props.Add(("FunctionReference", FunctionReference(name, outer, options)));
                    }
                    break;
                }

                case K2Node_CallFunction call:
                    if (call.Pure)
                    {
                        props.Add(("bIsPureFunc", "True"));
                        props.Add(("bDefaultsToPureFunc", "True"));
                    }
                    props.Add(("FunctionReference", FunctionReference(call.FunctionName, call.OuterName, options)));
                    break;

                case K2Node_CallDelegate delegateNode:
                    props.Add(("DelegateReference", DelegateReference(delegateNode.DelegateData, options)));
                    break;

                case K2Node_AddDelegate addDelegate:
                    props.Add(("DelegateReference", DelegateReference(addDelegate.DelegateData, options)));
                    break;

                case K2Node_RemoveDelegate removeDelegate:
                    props.Add(("DelegateReference", DelegateReference(removeDelegate.DelegateData, options)));
                    break;

                case K2Node_ClearDelegate clearDelegate:
                    props.Add(("DelegateReference", DelegateReference(clearDelegate.DelegateData, options)));
                    break;

                case K2Node_VariableGet get:
                    props.Add(("VariableReference", VariableReference(get.Property, get.TargetPin != null, context)));
                    break;

                case K2Node_VariableSet set:
                    props.Add(("VariableReference", VariableReference(set.Property, set.HasContext, context)));
                    break;

                case K2Node_DynamicCast cast:
                    props.Add(("TargetType", ClassRef(NormalizeClassPath(cast.ClassName, options))));
                    if (cast.Pure)
                        props.Add(("bIsPureCast", "True"));
                    break;

                case K2Node_MakeArray:
                    props.Add(("NumInputs", node.Input.Count.ToString(CultureInfo.InvariantCulture)));
                    break;

                case K2Node_MakeSet:
                    props.Add(("NumInputs", node.Input.Count.ToString(CultureInfo.InvariantCulture)));
                    break;

                case K2Node_MakeMap:
                    props.Add(("NumInputs", (node.Input.Count / 2).ToString(CultureInfo.InvariantCulture)));
                    break;

                case K2Node_MakeStruct makeStruct:
                {
                    var structPath = NormalizePath(makeStruct.StructPath);
                    if (structPath == null && TryStructPath(makeStruct.StructName, out var fallback))
                        structPath = fallback;
                    if (structPath != null)
                        props.Add(("StructType", StructRef(structPath)));
                    break;
                }

                case K2Node_TemporaryVariable temporaryVariable:
                    props.Add(("VariableType", FormatPinTypeCompact(temporaryVariable.Type, context)));
                    break;

                case K2Node_Timeline timeline:
                {
                    if (!string.IsNullOrEmpty(timeline.TimelineGuid))
                        props.Add(("TimelineGuid", NormalizeGuidString(timeline.TimelineGuid)));
                    if (!string.IsNullOrEmpty(timeline.Name))
                        props.Add(("TimelineName", Quote(timeline.Name)));
                    break;
                }

                case K2Node_Tunnel tunnel:
                    props.Add(("bCanHaveInputs", tunnel.CanHaveInputs ? "True" : "False"));
                    props.Add(("bCanHaveOutputs", tunnel.CanHaveOutputs ? "True" : "False"));
                    break;

                case K2Node_SwitchEnum switchEnum:
                {
                    var selection = switchEnum.Input.FirstOrDefault(o => o != switchEnum.ExecPin);
                    var enumPath = NormalizePath(selection?.PinType.PinSubCategoryObject);
                    if (enumPath != null)
                        props.Add(("Enum", $"Enum'\"{enumPath}\"'"));
                    props.Add(("bHasDefaultPin", switchEnum.Output.Any(o => o.PinName == "Default") ? "True" : "False"));
                    break;
                }

                case K2Node_Switch:
                    props.Add(("bHasDefaultPin", node.Output.Any(o => o.PinName == "Default") ? "True" : "False"));
                    break;

                case K2Node_MacroInstance macro:
                {
                    if (TryStandardMacro(macro.Name, out var macroName, out var macroGuid))
                        props.Add(("MacroGraphReference",
                            $"(MacroGraph=EdGraph'\"/Engine/EditorBlueprintResources/StandardMacros.StandardMacros:{macroName}\"',GraphBlueprint=Blueprint'\"/Engine/EditorBlueprintResources/StandardMacros.StandardMacros\"',GraphGuid={macroGuid})"));

                    if (TryResolveMacroWildcard(macro, out var wildcardType))
                        props.Add(("ResolvedWildcardType", FormatPinTypeInner(wildcardType, context)));
                    break;
                }
            }
        }

        private static void WriteLocalVariables(StringBuilder sb, K2Node_FunctionEntry entry, ExportContext context)
        {
            if (entry.LocalVariables.Count == 0)
                return;

            var functionName = string.IsNullOrEmpty(entry.FunctionName) ? context.FunctionName ?? "" : entry.FunctionName;
            for (var i = 0; i < entry.LocalVariables.Count; i++)
            {
                var prop = entry.LocalVariables[i];
                var guid = context.GetLocalVarGuid(functionName, prop.Name);
                var flags = Convert.ToUInt64(prop.Flags);
                if (flags == 0)
                    flags = 5;
                sb.Append(' ', Indent).Append("LocalVariables(").Append(i.ToString(CultureInfo.InvariantCulture)).Append(")=(VarName=")
                    .Append(Quote(prop.Name))
                    .Append(",VarGuid=").Append(Hex(guid))
                    .Append(",VarType=").Append(FormatPinTypeCompact(prop.PinType, context))
                    .Append(",FriendlyName=NSLOCTEXT(\"KismetSchema\", \"Default\", ").Append(Quote(prop.Name)).Append(')')
                    .Append(",Category=NSLOCTEXT(\"KismetSchema\", \"Default\", \"Default\")")
                    .Append(",PropertyFlags=").Append(flags.ToString(CultureInfo.InvariantCulture))
                    .AppendLine(")");
            }
        }

        private static void WriteUserDefinedPins(StringBuilder sb, NodeInfo info, ExportContext context)
        {
            var isResult = info.Node is K2Node_FunctionResult;
            var desiredDirection = isResult ? "EGPD_Input" : "EGPD_Output";
            foreach (var pin in info.Pins)
            {
                if (pin.IsSynthetic || pin.IsExec)
                    continue;

                sb.Append(' ', Indent).Append("CustomProperties UserDefinedPin (PinName=").Append(Quote(pin.Name))
                    .Append(",PinType=").Append(FormatPinTypeCompact(pin.Type, context))
                    .Append(",DesiredPinDirection=").Append(desiredDirection);
                if (!string.IsNullOrEmpty(pin.Value))
                    sb.Append(",PinDefaultValue=").Append(Quote(pin.Value));
                sb.AppendLine(")");
            }
        }

        private static void WritePin(StringBuilder sb, PinInfo pin, ExportContext context)
        {
            var type = GetPinTypeFields(pin.Type, context, pin.SubCategoryMemberReference);
            var defaultObject = "None";
            string? defaultValue = null;

            if (pin.IsInput && !pin.HasLinks && !pin.IsExec && !pin.IsDelegate)
            {
                var value = pin.Value ?? "";
                if (pin.Name == "self" && value == "self")
                    value = "";

                if (!string.IsNullOrEmpty(value) && value != "#ERROR#")
                {
                    if (pin.Type.PinCategory is PinType.Object or PinType.Class or PinType.Interface)
                    {
                        if (value != "None")
                        {
                            var path = ResolveValueObjectPath(value, pin.Type.PinCategory, context.Options);
                            if (path != null)
                                defaultObject = Quote(path);
                        }
                    }
                    else if (pin.Type.PinCategory is PinType.SoftObject or PinType.SoftClass)
                    {
                        defaultValue = value;
                    }
                    else
                    {
                        defaultValue = value;
                    }
                }
            }

            if (defaultObject == "None" && pin.Name == "self" && pin.Hidden &&
                pin.Owner.Node is K2Node_CallFunction call && !IsSelfContextOuter(call.OuterName, context.Options) &&
                NormalizePath(call.OuterName) is { } outerPath)
            {
                defaultObject = Quote(ToDefaultObjectPath(outerPath));
            }

            sb.Append(' ', Indent).Append("CustomProperties Pin (")
                .Append("PinId=").Append(Hex(pin.Id))
                .Append(",PinName=").Append(Quote(pin.Name));

            if (!string.IsNullOrEmpty(pin.FriendlyName) && pin.FriendlyName != pin.Name)
                sb.Append(",PinFriendlyName=NSLOCTEXT(\"K2Node\", \"PinFriendlyName\", ").Append(Quote(pin.FriendlyName)).Append(')');

            sb.Append(",PinToolTip=\"\"")
                .Append(",PinType.PinCategory=").Append(Quote(type.Category))
                .Append(",PinType.PinSubCategory=").Append(Quote(type.SubCategory))
                .Append(",PinType.PinSubCategoryObject=").Append(type.SubCategoryObject)
                .Append(",PinType.PinSubCategoryMemberReference=").Append(type.SubCategoryMemberReference)
                .Append(",PinType.PinValueType=").Append(type.ValueType)
                .Append(",PinType.ContainerType=").Append(type.Container)
                .Append(",PinType.bIsReference=").Append(type.IsReference ? "True" : "False")
                .Append(",PinType.bIsConst=False,PinType.bIsWeakPointer=False,PinType.bIsUObjectWrapper=False,PinType.bSerializeAsSinglePrecisionFloat=False");

            if (!pin.IsInput)
                sb.Append(",Direction=\"EGPD_Output\"");

            if (defaultValue != null)
                sb.Append(",DefaultValue=").Append(Quote(defaultValue));

            if (defaultObject != "None")
                sb.Append(",DefaultObject=").Append(defaultObject);

            if (pin.Links.Count > 0)
            {
                var linked = new StringBuilder();
                foreach (var target in pin.Links)
                    linked.Append(target.Owner.ObjectName).Append(' ').Append(Hex(target.Id)).Append(',');
                if (linked.Length > 0)
                    sb.Append(",LinkedTo=(").Append(linked).Append(')');
            }

            sb.Append(",PersistentGuid=00000000000000000000000000000000")
                .Append(",bHidden=").Append(pin.Hidden ? "True" : "False")
                .Append(",bNotConnectable=False,bDefaultValueIsReadOnly=False,bDefaultValueIsIgnored=False,bAdvancedView=False,bOrphanedPin=False,")
                .AppendLine(")");
        }

        private readonly struct PinTypeFields
        {
            public readonly string Category;
            public readonly string SubCategory;
            public readonly string SubCategoryObject;
            public readonly string SubCategoryMemberReference;
            public readonly string ValueType;
            public readonly string Container;
            public readonly bool IsReference;

            public PinTypeFields(string category, string subCategory, string subCategoryObject, string memberReference, string valueType, string container, bool isReference)
            {
                Category = category;
                SubCategory = subCategory;
                SubCategoryObject = subCategoryObject;
                SubCategoryMemberReference = memberReference;
                ValueType = valueType;
                Container = container;
                IsReference = isReference;
            }
        }

        private static PinTypeFields GetPinTypeFields(GraphPinType type, ExportContext context, string memberReference = "()")
        {
            var (category, subCategory) = MapPinCategory(type.PinCategory);
            var subCategoryObject = BuildObjectReference(type.PinCategory, type.PinSubCategoryObject, context.Options);

            var valueType = "()";
            if (type.ContainerType == EPinContainerType.Map)
            {
                var valueKind = type.PinSubCategory;
                if (valueKind != PinType.Unknown || !IsNone(type.PinValueTypeSubCategoryObject))
                {
                    var (valueCategory, valueSubCategory) = MapPinCategory(valueKind);
                    var valueObject = BuildObjectReference(valueKind, type.PinValueTypeSubCategoryObject, context.Options);
                    var terminal = new StringBuilder();
                    terminal.Append("(TerminalCategory=").Append(Quote(valueCategory));
                    if (!string.IsNullOrEmpty(valueSubCategory))
                        terminal.Append(",TerminalSubCategory=").Append(Quote(valueSubCategory));
                    if (valueObject != "None")
                        terminal.Append(",TerminalSubCategoryObject=").Append(valueObject);
                    terminal.Append(')');
                    valueType = terminal.ToString();
                }
            }

            return new PinTypeFields(category, subCategory, subCategoryObject, memberReference, valueType,
                type.ContainerType.ToString(), type.IsReference);
        }

        private static string FormatPinTypeInner(GraphPinType type, ExportContext context, string memberReference = "()")
        {
            var f = GetPinTypeFields(type, context, memberReference);
            return $"(PinCategory={Quote(f.Category)},PinSubCategory={Quote(f.SubCategory)},PinSubCategoryObject={f.SubCategoryObject},PinSubCategoryMemberReference={f.SubCategoryMemberReference},PinValueType={f.ValueType},ContainerType={f.Container},bIsReference={(f.IsReference ? "True" : "False")},bIsConst=False,bIsWeakPointer=False,bIsUObjectWrapper=False,bSerializeAsSinglePrecisionFloat=False,)";
        }

        /// <summary>Compact FEdGraphPinType text used by VarType, VariableType and UserDefinedPin properties.</summary>
        private static string FormatPinTypeCompact(GraphPinType type, ExportContext context, string memberReference = "()")
        {
            var f = GetPinTypeFields(type, context, memberReference);
            var sb = new StringBuilder("(PinCategory=").Append(Quote(f.Category));
            if (!string.IsNullOrEmpty(f.SubCategory))
                sb.Append(",PinSubCategory=").Append(Quote(f.SubCategory));
            if (f.SubCategoryObject != "None")
                sb.Append(",PinSubCategoryObject=").Append(f.SubCategoryObject);
            if (f.SubCategoryMemberReference != "()")
                sb.Append(",PinSubCategoryMemberReference=").Append(f.SubCategoryMemberReference);
            if (f.ValueType != "()")
                sb.Append(",PinValueType=").Append(f.ValueType);
            if (f.Container != "None")
                sb.Append(",ContainerType=").Append(f.Container);
            if (f.IsReference)
                sb.Append(",bIsReference=True");
            sb.Append(')');
            return sb.ToString();
        }

        private static (string Category, string SubCategory) MapPinCategory(PinType type)
        {
            return type switch
            {
                PinType.exec => ("exec", ""),
                PinType.Bool => ("bool", ""),
                PinType.Byte => ("byte", ""),
                PinType.Enum => ("byte", ""),
                PinType.Int => ("int", ""),
                PinType.Int64 => ("int64", ""),
                PinType.Float => ("real", "float"),
                PinType.Double => ("real", "double"),
                PinType.Name => ("name", ""),
                PinType.String => ("string", ""),
                PinType.Text => ("text", ""),
                PinType.Vector or PinType.Rotator or PinType.Transform or PinType.Struct => ("struct", ""),
                PinType.Interface => ("interface", ""),
                PinType.Object => ("object", ""),
                PinType.SoftObject => ("softobject", ""),
                PinType.Class => ("class", ""),
                PinType.SoftClass => ("softclass", ""),
                PinType.Delegate => ("delegate", ""),
                _ => ("wildcard", ""),
            };
        }

        private static string BuildObjectReference(PinType kind, string? rawPath, BlueprintClipboardOptions options)
        {
            var path = ResolveObjectPath(rawPath, kind, options);
            if (path == null)
                return "None";

            return kind switch
            {
                PinType.Enum => $"Enum'\"{path}\"'",
                PinType.Byte => rawPath == null || IsNone(rawPath) ? "None" : $"Enum'\"{path}\"'",
                PinType.Vector or PinType.Rotator or PinType.Transform or PinType.Struct => StructRef(path),
                PinType.Object or PinType.Interface or PinType.Class or PinType.SoftObject or PinType.SoftClass => ClassRef(path),
                _ => "None",
            };
        }

        private static string? ResolveObjectPath(string? rawPath, PinType kind, BlueprintClipboardOptions options)
        {
            var raw = CleanRaw(rawPath);
            if (raw == null)
            {
                return kind switch
                {
                    PinType.Vector => "/Script/CoreUObject.Vector",
                    PinType.Rotator => "/Script/CoreUObject.Rotator",
                    PinType.Transform => "/Script/CoreUObject.Transform",
                    _ => null,
                };
            }

            if (raw.StartsWith('/'))
                return raw;
            if (raw.Contains('/'))
                return "/" + raw.TrimStart('/');
            if (raw.Contains('.'))
                return "/Script/" + raw;

            if (kind is PinType.Struct or PinType.Vector or PinType.Rotator or PinType.Transform && TryStructPath(raw, out var structPath))
                return structPath;

            if (options.BlueprintClassPath != null)
            {
                var bp = NormalizePath(options.BlueprintClassPath);
                if (bp != null && (ShortName(bp).Equals(raw, StringComparison.OrdinalIgnoreCase) ||
                                   ShortName(bp).TrimEnd('_', 'C').Equals(raw, StringComparison.OrdinalIgnoreCase)))
                    return bp;
            }

            if (TryKnownClassPath(raw, out var knownPath))
                return knownPath;

            return "/Script/Engine." + raw;
        }

        private static string? ResolveValueObjectPath(string value, PinType kind, BlueprintClipboardOptions options)
        {
            var raw = CleanRaw(value);
            if (raw == null || raw == "self")
                return null;
            return ResolveObjectPath(raw, kind, options);
        }

        private static bool TryKnownClassPath(string name, out string path)
        {
            switch (name)
            {
                case "Object":
                case "Class":
                case "ScriptStruct":
                case "Interface":
                    path = "/Script/CoreUObject." + name;
                    return true;
                case "Actor":
                case "Pawn":
                case "Character":
                case "PlayerController":
                case "GameModeBase":
                case "GameMode":
                case "GameStateBase":
                case "PlayerState":
                case "HUD":
                case "WorldSettings":
                case "MainPlayerCamera":
                case "GameplayStatics":
                case "KismetMathLibrary":
                case "KismetStringLibrary":
                case "KismetSystemLibrary":
                case "KismetArrayLibrary":
                    path = "/Script/Engine." + name;
                    return true;
                case "UserWidget":
                case "Widget":
                case "WidgetComponent":
                case "Button":
                case "CheckBox":
                case "Image":
                case "TextBlock":
                case "EditableText":
                case "CanvasPanel":
                case "Overlay":
                case "HorizontalBox":
                case "VerticalBox":
                case "ScrollBox":
                case "SizeBox":
                case "Border":
                case "ProgressBar":
                case "Slider":
                case "ComboBox":
                case "ListView":
                case "TileView":
                    path = "/Script/UMG." + name;
                    return true;
                default:
                    path = "";
                    return false;
            }
        }

        private static string NormalizeClassPath(string? className, BlueprintClipboardOptions options)
        {
            var raw = CleanRaw(className);
            if (raw == null)
                return NormalizePath(options.ParentClassPath) ?? "/Script/Engine.Object";

            if (raw.StartsWith('/'))
                return raw;
            if (raw.Contains('/'))
                return "/" + raw.TrimStart('/');
            if (raw.Contains('.'))
                return "/Script/" + raw;

            if (options.BlueprintClassPath != null)
            {
                var bp = NormalizePath(options.BlueprintClassPath);
                if (bp != null && (ShortName(bp).Equals(raw, StringComparison.OrdinalIgnoreCase) ||
                                   ShortName(bp).TrimEnd('_', 'C').Equals(raw, StringComparison.OrdinalIgnoreCase)))
                    return bp;
            }

            return ResolveObjectPath(raw, PinType.Class, options) ?? "/Script/Engine." + raw;
        }

        private static string FunctionReference(string functionName, string? outerName, BlueprintClipboardOptions options)
        {
            if (IsSelfContextOuter(outerName, options))
                return $"(MemberName={Quote(functionName)},bSelfContext=True)";

            var outerPath = ResolveOuterPath(outerName);
            return $"(MemberParent={ClassRef(outerPath)},MemberName={Quote(functionName)})";
        }

        private static bool IsSelfContextOuter(string? outerName, BlueprintClipboardOptions options)
        {
            var outer = NormalizePath(outerName);
            if (outer == null)
                return true;
            var bp = NormalizePath(options.BlueprintClassPath);
            if (bp == null)
                return false;
            if (outer.Equals(bp, StringComparison.OrdinalIgnoreCase))
                return true;
            var dot = bp.LastIndexOf('.');
            if (dot > 0 && outer.Equals(bp[..dot], StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private static string ResolveOuterPath(string? outerName)
        {
            var raw = CleanRaw(outerName) ?? "Object";
            if (raw.StartsWith('/'))
                return raw;
            if (raw.Contains('/'))
                return "/" + raw.TrimStart('/');
            if (raw.Contains('.'))
                return "/Script/" + raw;
            return "/Script/Engine." + raw;
        }

        private static string VariableReference(PropertyData? property, bool hasContext, ExportContext context)
        {
            if (property == null)
                return "(MemberName=\"None\")";

            var name = property.Name ?? "";
            if (property.OwnerObject is UFunction function)
            {
                var scope = string.IsNullOrEmpty(function.Name) ? (context.FunctionName ?? "") : function.Name;
                var guid = context.GetLocalVarGuid(scope, name);
                return $"(MemberScope={Quote(scope)},MemberName={Quote(name)},MemberGuid={Hex(guid)})";
            }

            if (!hasContext)
                return $"(MemberName={Quote(name)},MemberGuid=00000000000000000000000000000000,bSelfContext=True)";

            var owner = NormalizePath(property.Owner);
            if (owner == null)
            {
                var fallback = NormalizePath(context.Options.ParentClassPath) ?? "/Script/Engine.Object";
                return $"(MemberParent={ClassRef(fallback)},MemberName={Quote(name)})";
            }

            var parentRef = property.OwnerObject is UScriptStruct ? StructRef(owner) : ClassRef(owner);
            return $"(MemberParent={parentRef},MemberName={Quote(name)})";
        }

        private static string DelegateReference(DelegateData data, BlueprintClipboardOptions options)
        {
            var name = !string.IsNullOrEmpty(data.Name) ? data.Name : "Delegate";
            if (data.OwnerObject is UFunction function)
            {
                var scope = string.IsNullOrEmpty(function.Name) ? (options.FunctionName ?? "") : function.Name;
                return $"(MemberScope={Quote(scope)},MemberName={Quote(name)},MemberGuid=00000000000000000000000000000000)";
            }

            var owner = NormalizePath(data.Owner);
            if (owner == null || IsSelfContextOuter(owner, options))
                return $"(MemberName={Quote(name)},MemberGuid=00000000000000000000000000000000,bSelfContext=True)";

            var parentRef = data.OwnerObject is UScriptStruct ? StructRef(owner) : ClassRef(owner);
            return $"(MemberParent={parentRef},MemberName={Quote(name)})";
        }

        private static (string? Name, string? Outer) GetPromotableFunction(K2Node_PromotableOperator node)
        {
            switch (node.NodeInstr)
            {
                case EX_FinalFunction final:
                    return (final.StackNode?.Name, final.StackNode?.ResolvedObject?.Outer?.GetPathName());
                case EX_VirtualFunction virt:
                    return (virt.VirtualFunctionName.ToString(), null);
                default:
                    return (null, null);
            }
        }

        private static string? GetUeClass(BPNode node)
        {
            const string prefix = "/Script/BlueprintGraph.";
            switch (node)
            {
                case UnknownNode:
                    return null;

                case K2Node_InputKey:
                    return prefix + "K2Node_InputKey";
                case K2Node_InputAxisKey:
                    return prefix + "K2Node_InputAxisKey";
                case K2Node_InputAxisEvent:
                    return prefix + "K2Node_InputAxisEvent";
                case K2Node_InputAction:
                    return prefix + "K2Node_InputAction";
                case K2Node_EnhancedInputAction:
                    return "/Script/EnhancedInput.K2Node_EnhancedInputAction";
                case K2Node_ComponentBoundEvent:
                    return prefix + "K2Node_ComponentBoundEvent";
                case K2Node_WidgetAnimationEvent:
                    return "/Script/UMGEditor.K2Node_WidgetAnimationEvent";
                case K2Node_Event ev:
                    return IsOverrideEvent(ev) ? prefix + "K2Node_Event" : prefix + "K2Node_CustomEvent";
                case K2Node_FunctionEntry:
                    return prefix + "K2Node_FunctionEntry";
                case K2Node_FunctionResult:
                    return prefix + "K2Node_FunctionResult";

                case K2Node_CallArrayFunction:
                    return prefix + "K2Node_CallArrayFunction";
                case K2Node_PromotableOperator:
                case K2Node_CallFunction:
                    return prefix + "K2Node_CallFunction";
                case K2Node_CallDelegate:
                    return prefix + "K2Node_CallDelegate";
                case K2Node_AddDelegate:
                    return prefix + "K2Node_AddDelegate";
                case K2Node_RemoveDelegate:
                    return prefix + "K2Node_RemoveDelegate";
                case K2Node_ClearDelegate:
                    return prefix + "K2Node_ClearDelegate";

                case K2Node_VariableGet:
                    return prefix + "K2Node_VariableGet";
                case K2Node_VariableSet:
                    return prefix + "K2Node_VariableSet";
                case K2Node_GetArrayItem:
                    return prefix + "K2Node_GetArrayItem";
                case K2Node_AssignmentStatement:
                    return prefix + "K2Node_AssignmentStatement";
                case K2Node_TemporaryVariable:
                    return prefix + "K2Node_TemporaryVariable";
                case K2Node_ClassDynamicCast:
                    return prefix + "K2Node_ClassDynamicCast";
                case K2Node_DynamicCast:
                    return prefix + "K2Node_DynamicCast";

                case K2Node_IfThenElse:
                    return prefix + "K2Node_IfThenElse";
                case K2Node_ExecutionSequence:
                    return prefix + "K2Node_ExecutionSequence";
                case K2Node_SwitchEnum:
                    return prefix + "K2Node_SwitchEnum";
                case K2Node_SwitchInteger:
                    return prefix + "K2Node_SwitchInteger";
                case K2Node_SwitchString:
                    return prefix + "K2Node_SwitchString";
                case K2Node_SwitchName:
                    return prefix + "K2Node_SwitchName";
                case K2Node_Switch:
                    return prefix + "K2Node_Switch";

                case K2Node_MakeArray:
                    return prefix + "K2Node_MakeArray";
                case K2Node_MakeSet:
                    return prefix + "K2Node_MakeSet";
                case K2Node_MakeMap:
                    return prefix + "K2Node_MakeMap";
                case K2Node_MakeStruct:
                    return prefix + "K2Node_MakeStruct";
                case K2Node_Select:
                    return prefix + "K2Node_Select";

                case K2Node_MacroInstance:
                    return prefix + "K2Node_MacroInstance";
                case K2Node_Timeline:
                    return prefix + "K2Node_Timeline";
                case K2Node_Tunnel:
                    return prefix + "K2Node_Tunnel";
                case K2Node_GenericCreateObject:
                    return prefix + "K2Node_GenericCreateObject";
                case K2Node_CreateWidget:
                    return "/Script/UMGEditor.K2Node_CreateWidget";
                case K2Node_SpawnActorFromClass:
                    return prefix + "K2Node_SpawnActorFromClass";
                default:
                    return null;
            }
        }

        private static bool IsOverrideEvent(K2Node_Event ev)
        {
            if (ev.IsOverrideEvent)
                return true;
            return ev.FunctionName is "ReceiveBeginPlay" or "ReceiveTick" or "ReceiveEndPlay" or "ReceiveDestroyed" or "OnConstruction" or "OnReset";
        }

        private static bool IsCustomEventNode(BPNode node)
        {
            return node is K2Node_Event ev &&
                   node is not K2Node_InputAction &&
                   node is not K2Node_InputKey &&
                   node is not K2Node_InputAxisKey &&
                   node is not K2Node_InputAxisEvent &&
                   node is not K2Node_EnhancedInputAction &&
                   node is not K2Node_ComponentBoundEvent &&
                   node is not K2Node_WidgetAnimationEvent &&
                   !IsOverrideEvent(ev);
        }

        private static bool TryResolveMacroWildcard(K2Node_MacroInstance macro, out GraphPinType type)
        {
            var wildcardPins = macro.Input.Concat(macro.Output)
                .Where(o => o.PinType.PinCategory is PinType.Unknown or PinType.Wildcard)
                .ToList();
            if (wildcardPins.Count == 0)
            {
                type = default;
                return false;
            }

            foreach (var pin in wildcardPins)
            {
                foreach (var linked in pin.LinkedTo)
                {
                    if (linked.PinType.PinCategory is not (PinType.Unknown or PinType.Wildcard))
                    {
                        type = linked.PinType;
                        return true;
                    }
                }
            }

            type = wildcardPins[0].PinType;
            return true;
        }

        private static string MapMacroPinName(string macroName, string original)
        {
            var key = macroName.Replace(" ", "").Replace("_", "").ToLowerInvariant();
            switch (key)
            {
                case "foreachloop":
                case "foreachloopwithbreak":
                case "reverseforeachloop":
                    if (original == "then") return "Exec";
                    if (original == "Loop Body") return "LoopBody";
                    break;
                case "forloop":
                case "forloopwithbreak":
                    if (original is "then" or "Execute" or "exec") return "execute";
                    if (original == "First Index") return "FirstIndex";
                    if (original == "Last Index") return "LastIndex";
                    if (original == "Loop Body") return "LoopBody";
                    break;
                case "doonce":
                case "flipflop":
                    if (original == "then") return "execute";
                    if (original == "Is A") return "IsA";
                    break;
                case "whileloop":
                    if (original is "then" or "exec") return "execute";
                    if (original == "Loop Body") return "LoopBody";
                    break;
                case "don":
                    if (original == "Enter") return "execute";
                    if (original == "Exit") return "then";
                    break;
            }
            return original;
        }

        private static string MapTimelinePinName(string original)
        {
            return original switch
            {
                "Play from Start" => "PlayFromStart",
                "Reverse from End" => "ReverseFromEnd",
                "Set New Time" => "SetNewTime",
                "New Time" => "NewTime",
                _ => original,
            };
        }

        private static bool TryStandardMacro(string macroName, out string graphName, out string graphGuid)
        {
            var key = macroName.Replace(" ", "").Replace("_", "").ToLowerInvariant();
            switch (key)
            {
                case "foreachloop":
                    graphName = "ForEachLoop"; graphGuid = "99DBFD5540A796041F72A5A9DA655026"; return true;
                case "foreachloopwithbreak":
                    graphName = "ForEachLoopWithBreak"; graphGuid = "F07560274C5742E391E84B8F394CFB36"; return true;
                case "forloop":
                    graphName = "ForLoop"; graphGuid = "55C904AF4B45FE1761FB55A8DB9FB801"; return true;
                case "forloopwithbreak":
                    graphName = "ForLoopWithBreak"; graphGuid = "1FCFFE2843C702031581E5A273BD4C6B"; return true;
                case "reverseforeachloop":
                    graphName = "ReverseForEachLoop"; graphGuid = "00000000000000000000000000000000"; return true;
                case "doonce":
                    graphName = "DoOnce"; graphGuid = "1281F54248A2ECB5B8B2C5B24AE6FDF4"; return true;
                case "don":
                    graphName = "DoN"; graphGuid = "00000000000000000000000000000000"; return true;
                case "flipflop":
                    graphName = "FlipFlop"; graphGuid = "00000000000000000000000000000000"; return true;
                case "whileloop":
                    graphName = "WhileLoop"; graphGuid = "FA93B260444755CD702C21A123E9A987"; return true;
                case "isvalid":
                    graphName = "IsValid"; graphGuid = "64422BCD430703FF5CAEA8B79A32AA65"; return true;
                case "foreachenum":
                    graphName = "ForEachEnum"; graphGuid = "00000000000000000000000000000000"; return true;
                case "dooncemultiinput":
                    graphName = "DoOnceMultiInput"; graphGuid = "00000000000000000000000000000000"; return true;
                default:
                    graphName = "";
                    graphGuid = "";
                    return false;
            }
        }

        private static string ClassRef(string path)
        {
            path = NormalizePath(path) ?? "/Script/Engine.Object";
            var token = path.EndsWith("_C", StringComparison.OrdinalIgnoreCase) ? "BlueprintGeneratedClass" : "Class";
            return $"{token}'\"{path}\"'";
        }

        private static string StructRef(string path)
        {
            path = NormalizePath(path) ?? "/Script/CoreUObject.Vector";
            var token = path.StartsWith("/Script/", StringComparison.OrdinalIgnoreCase) ? "ScriptStruct" : "UserDefinedStruct";
            return $"{token}'\"{path}\"'";
        }

        private static string MakeMemberParentRef(string path)
        {
            path = NormalizePath(path) ?? "/Script/Engine.Object";
            if (path.EndsWith("_C", StringComparison.OrdinalIgnoreCase))
                return $"BlueprintGeneratedClass'\"{path}\"'";
            var lastSlash = path.LastIndexOf('/');
            var dotAfterSlash = lastSlash >= 0 ? path.IndexOf('.', lastSlash + 1) : path.IndexOf('.');
            return dotAfterSlash < 0 ? $"Package'\"{path}\"'" : $"Class'\"{path}\"'";
        }

        private static string GetObjectRefToken(string path, string? classNamePath)
        {
            if (!string.IsNullOrEmpty(classNamePath))
            {
                var clean = CleanRaw(classNamePath);
                if (!string.IsNullOrEmpty(clean))
                {
                    var shortName = clean[(clean.LastIndexOfAny(['.', '/']) + 1)..];
                    if (shortName.Length > 0)
                        return SanitizeIdentifier(shortName);
                }
            }
            return "InputAction";
        }

        private static string ToDefaultObjectPath(string classPath)
        {
            var path = NormalizePath(classPath) ?? classPath;
            var dot = path.LastIndexOf('.');
            var slash = path.LastIndexOf('/');
            if (dot <= slash)
                return path;
            var package = path[..dot];
            var name = path[(dot + 1)..];
            return $"{package}.Default__{name}";
        }

        private static bool TryStructPath(string shortName, out string path)
        {
            switch (shortName)
            {
                case "Vector": path = "/Script/CoreUObject.Vector"; return true;
                case "Rotator": path = "/Script/CoreUObject.Rotator"; return true;
                case "Transform": path = "/Script/CoreUObject.Transform"; return true;
                case "Color": path = "/Script/CoreUObject.Color"; return true;
                case "LinearColor": path = "/Script/CoreUObject.LinearColor"; return true;
                case "Guid": path = "/Script/CoreUObject.Guid"; return true;
                case "Box": path = "/Script/CoreUObject.Box"; return true;
                case "Box2D": path = "/Script/CoreUObject.Box2D"; return true;
                case "IntPoint": path = "/Script/CoreUObject.IntPoint"; return true;
                case "IntVector": path = "/Script/CoreUObject.IntVector"; return true;
                case "Quat": path = "/Script/CoreUObject.Quat"; return true;
                case "Matrix": path = "/Script/CoreUObject.Matrix"; return true;
                case "Plane": path = "/Script/CoreUObject.Plane"; return true;
                case "Vector2D": path = "/Script/CoreUObject.Vector2D"; return true;
                case "Vector4": path = "/Script/CoreUObject.Vector4"; return true;
                case "DateTime": path = "/Script/CoreUObject.DateTime"; return true;
                case "Timespan": path = "/Script/CoreUObject.Timespan"; return true;
                default: path = ""; return false;
            }
        }

        private static string? CleanRaw(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;
            var s = raw.Trim();
            if (s is "None" or "\"None\"")
                return null;
            if (s.Contains('\'') && s.EndsWith("'"))
            {
                var q1 = s.IndexOf('"');
                var q2 = s.LastIndexOf('"');
                if (q1 >= 0 && q2 > q1)
                    s = s.Substring(q1 + 1, q2 - q1 - 1);
                else
                {
                    var a = s.IndexOf('\'');
                    if (a >= 0)
                        s = s[(a + 1)..^1];
                }
            }
            if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
                s = s[1..^1];
            s = s.Replace('\\', '/').Trim();
            if (s.Length == 0 || s == "None")
                return null;
            return s;
        }

        private static string? NormalizePath(string? raw)
        {
            var s = CleanRaw(raw);
            if (s == null)
                return null;
            if (!s.StartsWith('/'))
                s = "/" + s;
            return s;
        }

        private static bool IsNone(string? value)
        {
            return string.IsNullOrWhiteSpace(value) || value.Trim() is "None" or "\"None\"";
        }

        private static string ShortName(string path)
        {
            var slash = path.LastIndexOf('/');
            var name = slash >= 0 ? path[(slash + 1)..] : path;
            var dot = name.LastIndexOf('.');
            return dot >= 0 ? name[(dot + 1)..] : name;
        }

        private static string NormalizeGuidString(string value)
        {
            return Guid.TryParse(value, out var guid) ? Hex(guid) : value.Replace("-", "").ToUpperInvariant();
        }

        private static string Hex(Guid guid) => guid.ToString("N").ToUpperInvariant();

        private static string SanitizeIdentifier(string value)
        {
            var sb = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                if (char.IsLetterOrDigit(c) || c == '_')
                    sb.Append(c);
            }
            return sb.Length == 0 ? "Object" : sb.ToString();
        }

        private static string Quote(string? value) => "\"" + Escape(value ?? "") + "\"";

        private static string Escape(string value)
        {
            var sb = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }
}
