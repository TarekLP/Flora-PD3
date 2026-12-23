using FModel.BlueprintGraph.Signatures;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Kismet;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.Utils;
using FModel.BlueprintGraph.Engine;
using static FModel.BlueprintGraph.Engine.Utils;
using static FModel.BlueprintGraph.Engine.PropertiesUtils;

namespace FModel.BlueprintGraph.Assets
{
    public class Asset
    {
        public string ObjectName = null!;
        public string Name = null!;
        public bool IsBP;
        public UBlueprintGeneratedClass? GeneratedClass;
        public UObject? ClassDefaultObject;

        public UFunction? UbergraphFunction;

        private readonly List<UFunction> _events = [];
        public List<UFunction> SortedEvents = [];
        public Dictionary<string, UFunction> Events = [];
        public readonly List<UFunction> Functions = [];
        public readonly Dictionary<string, PropertyData> LoadedProperties = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<PropertyData> ParentProperties = [];

        public readonly List<ComponentDelegateData> ComponentDelegates = [];
        public readonly List<InputEventData> InputEvents = [];
        public readonly List<WidgetAnimationEventData> WidgetAnimationEvents = [];
        public readonly List<TimelineData> Timelines = [];
        
        public readonly string SuperStruct;
        public readonly HashSet<string> OverridableEvents = new(StringComparer.Ordinal);
        private bool _hasParentFunctionMap;
        
        public Asset(IPackage package, string name, bool reorderEvents = true)
        {
            Name = package.Name;
            
            // try to find generated class with the name "{FileName}_C"
            int index = package.GetExportIndex($"{name}_C", StringComparison.OrdinalIgnoreCase);
        
            // if generated class have a different name from filename,
            // trying to find export with generated class
            if (index < 0)
                index = GetBPClassIndex(package);
            
            if (index < 0 || package.ExportsLazy[index].Value is not UBlueprintGeneratedClass BPClass)
                return;
        
            IsBP = true;
            GeneratedClass = BPClass;
            ClassDefaultObject = GeneratedClass.ClassDefaultObject.Load<UObject>();
            SuperStruct = GeneratedClass.SuperStruct.ResolvedObject?.GetPathName() ?? "None";
            ProcessBPClass(reorderEvents);
            CollectParentEvents();
        }

        private void CollectParentEvents()
        {
            try
            {
                UClass? parent = GeneratedClass?.SuperStruct.Load<UClass>();
                while (parent != null)
                {
                    _hasParentFunctionMap = true;
                    foreach (var name in parent.FuncMap.Keys)
                        OverridableEvents.Add(name.ToString());
                    if (parent.SuperStruct.IsNull)
                        break;
                    if (!parent.SuperStruct.TryLoad<UClass>(out parent) || parent == null)
                        break;
                }
            }
            catch
            {
                // mappings-only games may not expose parent functions; the exporter falls back to common event names
            }
        }

        public bool IsOverrideEvent(string name)
        {
            if (_hasParentFunctionMap)
                return OverridableEvents.Contains(name);
            return name.StartsWith("Receive", StringComparison.Ordinal) ||
                   name is "BeginPlay" or "Tick" or "EndPlay" or "Destroyed" or "OnConstruction" or "OnReset";
        }

        public bool IsEvent(UFunction? func) => _events.Contains(func);

        private void ProcessBPClass(bool reorderEvents)
        {
            ObjectName = GeneratedClass!.Name;
            var functions = GeneratedClass.FuncMap.Select(o => o.Value.ResolvedObject?.Object?.Value).OfType<UFunction>().ToArray();
            
            // finding ubergraph
            UbergraphFunction = GeneratedClass.UberGraphFunction?.Load<UFunction>();

            // finding events/functions
            foreach (UFunction func in functions)
            {
                // skip delegate signatures and ubergraph itself
                if (func.FunctionFlags.HasFlag(EFunctionFlags.FUNC_Delegate) || func == UbergraphFunction)
                    continue;

                if (IsUbergraphEvent(func.ScriptBytecode))
                    _events.Add(func);
                else
                    Functions.Add(func);
            }

            SortedEvents = reorderEvents ? _events.OrderBy(o => GetUbergraphEntryPoint(o.ScriptBytecode)).ToList() : _events;
            Events = SortedEvents.ToDictionary(o => o.Name, o => o);

            // get dynamic bindings
            foreach (var index in GeneratedClass.DynamicBindingObjects)
            {
                var bindingObj = index?.ResolvedObject?.Object?.Value;
                if (bindingObj == null) continue;
                if (bindingObj.Class?.Name.ToString() == "ComponentDelegateBinding")
                {
                    ComponentDelegates.AddRange(GetComponentEvents(bindingObj));
                }
                else if (bindingObj.Class?.Name.ToString() == "WidgetAnimationDelegateBinding")
                {
                    WidgetAnimationEvents.AddRange(GetWidgetAnimationEvents(bindingObj));
                }
                else
                {
                    try
                    {
                        InputEvents.AddRange(GetInputEvents(bindingObj));
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        // unsupported (e.g. game specific) binding type, its events stay regular ubergraph events
                    }
                }
            }
            
            // rename component delegate event to friendly name
            foreach (var delegateData in ComponentDelegates.Where(o => o.FunctionName != "None"))
            {
                Events.Remove(delegateData.FunctionName);
                string eventName = $"{delegateData.DelegateName} ({delegateData.ComponentName})";
                // a handler that is a plain function (create_widget_handler) is not an ubergraph event stub
                if (!Events.ContainsKey(eventName) && _events.Find(o => o.Name == delegateData.FunctionName) is { } stub)
                {
                    Events[eventName] = stub;
                }
            }
            
            // rename input event to friendly name
            foreach (var inputEvent in InputEvents.Where(o => o.FunctionName != "None"))
            {
                Events.Remove(inputEvent.FunctionName);
                if (!Events.ContainsKey(inputEvent.Name))
                {
                    Events[inputEvent.Name] = _events.Find(o => o.Name == inputEvent.FunctionName)!;
                }
            }

            foreach (var index in GeneratedClass.Timelines)
            {
                Timelines.Add(GetTimelineData(index?.ResolvedObject?.Object?.Value));
            }

            foreach (var timeline in Timelines)
            {
                Events.Remove(timeline.UpdateFunctionName);
                Events.Remove(timeline.FinishedFunctionName);
            }

            T? GetPropValue<T>(AbstractPropertyHolder? obj, string name) where T : class
            {
                return obj?.Properties.FirstOrDefault(o => o.Name.ToString() == name)?.Tag?.GetValue(typeof(T)) as T;
            }
            
            string GetPropValueName(AbstractPropertyHolder? obj, string name)
            {
                return GetPropValue<object>(obj, name)?.ToString() ?? "None";
            }
            
            IEnumerable<T> GetPropsValues<T>(UScriptArray? obj) where T : class
            {
                return obj?.Properties.Select(o => o.GenericValue).OfType<T>() ?? [];
            }

            List<ComponentDelegateData> GetComponentEvents(UObject? obj)
            {
                List<ComponentDelegateData> result = [];

                if (obj?.Properties.FirstOrDefault()?.Tag?.GenericValue is UScriptArray eventsArray)
                {
                    foreach (var eventInfo in GetPropsValues<FScriptStruct>(eventsArray).Select(o => o.StructType)
                                 .OfType<FStructFallback>())
                    {
                        result.Add(new()
                        {
                            DelegateName = GetPropValueName(eventInfo, "DelegatePropertyName"),
                            FunctionName = GetPropValueName(eventInfo, "FunctionNameToBind"),
                            ComponentName = GetPropValueName(eventInfo, "ComponentPropertyName")
                        });
                    }
                }

                return result;
            }

            List<WidgetAnimationEventData> GetWidgetAnimationEvents(UObject? obj)
            {
                List<WidgetAnimationEventData> result = [];
                if (GetPropValue<UScriptArray>(obj, "WidgetAnimationDelegateBindings") is { } array)
                {
                    result.AddRange(GetPropsValues<FScriptStruct>(array)
                        .Select(o => o.StructType)
                        .OfType<FStructFallback>()
                        .Select(ev => new WidgetAnimationEventData()
                        {
                            FunctionName = GetPropValueName(ev, "FunctionNameToBind"),
                            AnimationName = GetPropValueName(ev, "AnimationToBind"),
                            Type = GetPropValueName(ev, "Action") switch
                            {
                                "EWidgetAnimationEvent::Started" or "Started" => WidgetAnimationEventType.Started,
                                "EWidgetAnimationEvent::Finished" or "Finished" => WidgetAnimationEventType.Finished,
                                _ => throw new ArgumentOutOfRangeException(),
                            },
                            UserTag = GetPropValueName(ev, "UserTag")
                        }));
                }
                return result;
            }
            
            List<InputEventData> GetInputEvents(UObject? obj)
            {
                List<InputEventData> result = [];
                InputEventType eventType = obj?.Class?.Name.ToString() switch
                {
                    "InputKeyDelegateBinding" => InputEventType.Key,
                    "InputAxisKeyDelegateBinding" => InputEventType.InputAxisKey,
                    "InputActionDelegateBinding" => InputEventType.InputAction,
                    "InputAxisDelegateBinding" => InputEventType.InputAxisAction,
                    "EnhancedInputActionDelegateBinding" => InputEventType.EnhancedInputAction,
                    _ => throw new ArgumentOutOfRangeException(),
                };
                
                if (obj?.Properties.FirstOrDefault()?.Tag?.GenericValue is UScriptArray eventsArray)
                {
                    foreach (var eventInfo in GetPropsValues<FScriptStruct>(eventsArray).Select(o => o.StructType).OfType<FStructFallback>())
                    {
                        string funcName = GetPropValueName(eventInfo, "FunctionNameToBind");

                        string actionName = "";
                        string actionPath = "";
                        string actionClass = "";
                        string keyName = "";
                        
                        string name = eventType switch
                        {
                            InputEventType.Key => funcName.SubstringBefore("_K2Node_").SubstringAfter("InpActEvt_").Replace('_', ' '),
                            InputEventType.InputAxisKey => funcName.SubstringBefore("_K2Node_").SubstringAfter("InpAxisKeyEvt_").Replace('_', ' '),
                            InputEventType.InputAction => $"InputAction {GetPropValueName(eventInfo, "InputActionName")}",
                            InputEventType.InputAxisAction => $"InputAxis {GetPropValueName(eventInfo, "InputAxisName")}",
                            InputEventType.EnhancedInputAction => $"EnhancedInputAction {GetPropValue<FPackageIndex>(eventInfo, "InputAction")?.Name ?? "None"}",
                            _ => throw new ArgumentOutOfRangeException(),
                        };

                        switch (eventType)
                        {
                            case InputEventType.Key:
                                keyName = funcName.SubstringBefore("_K2Node_").SubstringAfter("InpActEvt_");
                                break;
                            case InputEventType.InputAxisKey:
                                actionName = funcName.SubstringBefore("_K2Node_").SubstringAfter("InpAxisKeyEvt_");
                                keyName = actionName;
                                break;
                            case InputEventType.InputAction:
                            case InputEventType.InputAxisAction:
                                actionName = GetPropValueName(eventInfo, eventType == InputEventType.InputAction ? "InputActionName" : "InputAxisName");
                                break;
                            case InputEventType.EnhancedInputAction:
                            {
                                FPackageIndex? actionIndex = GetPropValue<FPackageIndex>(eventInfo, "InputAction");
                                if (actionIndex != null && !actionIndex.IsNull)
                                {
                                    actionPath = actionIndex.ResolvedObject?.GetPathName() ?? actionIndex.Name;
                                    actionClass = actionIndex.ResolvedObject?.Class?.GetPathName() ?? "";
                                }
                                actionName = actionIndex?.Name ?? "";
                                break;
                            }
                        }

                        string chordKey = GetKeyChordName(eventInfo, "InputChord", "InputKey", "AxisKey", "Key");
                        if (eventType is InputEventType.Key or InputEventType.InputAxisKey && !string.IsNullOrEmpty(chordKey))
                            keyName = chordKey;

                        bool GetBool(string propName)
                        {
                            return bool.TryParse(GetPropValue<object>(eventInfo, propName)?.ToString(), out bool value) && value;
                        }

                        string GetKeyChordName(AbstractPropertyHolder info, params string[] names)
                        {
                            foreach (var propName in names)
                            {
                                object? raw = GetPropValue<object>(info, propName);
                                if (raw == null) continue;
                                if (raw is FStructFallback chord)
                                {
                                    object? keyValue = chord.Properties.FirstOrDefault(o => o.Name == "Key" || o.Name == "KeyName")?.Tag?.GenericValue;
                                    if (keyValue is FStructFallback keyStruct)
                                        keyValue = keyStruct.Properties.FirstOrDefault(o => o.Name == "KeyName" || o.Name == "Key")?.Tag?.GenericValue;
                                    if (keyValue != null && keyValue.ToString() is { Length: > 0 } keyText && keyText != "None")
                                        return keyText;
                                }
                                if (raw.ToString() is { Length: > 0 } text && text != "None")
                                    return text;
                            }
                            return "";
                        }

                        InputEventPinType pinType;
                        
                        switch (eventType)
                        {
                            case InputEventType.Key:
                            case InputEventType.InputAction:
                            {
                                string type = GetPropValueName(eventInfo, "InputKeyEvent");
                                pinType = type switch
                                {
                                    "EInputEvent::IE_Pressed" or "IE_Pressed" => InputEventPinType.Pressed,
                                    "EInputEvent::IE_Released" or "IE_Released" => InputEventPinType.Released,
                                    _ => throw new ArgumentOutOfRangeException(),
                                };
                                break;
                            }
                            case InputEventType.InputAxisAction:
                            case InputEventType.InputAxisKey:
                            {
                                pinType = InputEventPinType.AxisExec;
                                break;
                            }
                            case InputEventType.EnhancedInputAction:
                            {
                                string type = GetPropValueName(eventInfo, "TriggerEvent");
                                pinType = type switch
                                {
                                    "ETriggerEvent::Triggered" => InputEventPinType.Triggered,
                                    "ETriggerEvent::Started" => InputEventPinType.Started,
                                    "ETriggerEvent::Ongoing" => InputEventPinType.Ongoing,
                                    "ETriggerEvent::Canceled" => InputEventPinType.Canceled,
                                    "ETriggerEvent::Completed" => InputEventPinType.Completed,
                                    _ => throw new ArgumentOutOfRangeException(),
                                };
                                break;
                            }
                            default:
                                throw new ArgumentOutOfRangeException();
                        }
                        
                        result.Add(new()
                        {
                            Name = name,
                            FunctionName = funcName,
                            PinType = pinType,
                            Type = eventType,
                            ActionName = actionName,
                            InputActionPath = actionPath,
                            InputActionClass = actionClass,
                            CtrlPressed = GetBool("bCtrlPressed"),
                            AltPressed = GetBool("bAltPressed"),
                            ShiftPressed = GetBool("bShiftPressed"),
                            CmdPressed = GetBool("bCmdPressed"),
                            ConsumeInput = GetBool("bConsumeInput"),
                            ExecuteWhenPaused = GetBool("bExecuteWhenPaused"),
                            OverrideParentBinding = GetBool("bOverrideParentBinding"),
                        });
                    }
                }

                return result;
            }

            TimelineData GetTimelineData(UObject? obj)
            {
                List<FloatTrack> floatTracks = [];
                if (GetPropValue<UScriptArray>(obj, "FloatTracks") is { } array)
                {
                    floatTracks.AddRange(GetPropsValues<FScriptStruct>(array)
                        .Select(o => o.StructType)
                        .OfType<FStructFallback>()
                        .Select(track => new FloatTrack()
                        {
                            //CurveFloat = GetPropValue<FPackageIndex>(track, "CurveFloat").ResolvedObject.Object.Value,
                            PropertyName = GetPropValueName(track, "PropertyName"),
                            TrackName = GetPropValueName(track, "TrackName"),
                            IsExternalCurve = bool.Parse(GetPropValue<object>(track, "bIsExternalCurve")?.ToString() ?? "false")
                        }));
                }

                return new()
                {
                    FloatTracks = floatTracks,
                    TimelineGuid = GetPropValueName(obj, "TimelineGuid"),
                    VariableName = GetPropValueName(obj, "VariableName"),
                    DirectionPropertyName = GetPropValueName(obj, "DirectionPropertyName"),
                    UpdateFunctionName = GetPropValueName(obj, "UpdateFunctionName"),
                    FinishedFunctionName = GetPropValueName(obj, "FinishedFunctionName"),
                };
            }
        }

        bool IsUbergraphEvent(KismetExpression[]? script)
        {
            if (script is not { Length: >= 3 } || UbergraphFunction == null)
                return false;
            
            return script[^3] switch
            {
                EX_LocalFinalFunction ex => ex.StackNode.IsExport && ex.StackNode.Load() == UbergraphFunction,
                EX_VirtualFunction ex => ex.VirtualFunctionName == UbergraphFunction.Name,
                _ => false,
            };
        }

        // Method to find index of generated class export index.
        // We don't want to load all exports to check their classes
        // so instead we resolve class names from ExportMap
        // (this will not load the exports themselves)
        /// <summary>
        /// Index of the first blueprint generated class export (widget and anim blueprints included), -1 when there is none.
        /// </summary>
        public static int GetBPClassIndex(IPackage package)
        {
            switch (package)
            {
                case Package pack:
                    for (int i = 0; i < pack.ExportMap.Length; i++)
                    {
                        if (pack.ExportMap[i].ClassName.Ends("BlueprintGeneratedClass"))
                            return i;
                    }
                    break;
                case IoPackage io:
                    for (int i = 0; i < io.ExportMap.Length; i++)
                    {
                        var classIndex = io.ResolveObjectIndex(io.ExportMap[i].ClassIndex)?.Object?.Value as UStruct;
                        if (classIndex?.Name.Ends("BlueprintGeneratedClass") == true)
                            return i;
                    }
                    break;
            }
            return -1;
        }
        
        public void LoadAllProperties(BlueprintGraphContext settings)
        {
            if (GeneratedClass == null) return;
            foreach (var prop in GetStructProperties(GeneratedClass))
            {
                if (ClassDefaultObject != null)
                    prop.SetPropertyDefaults(ClassDefaultObject);
                LoadedProperties.Add(prop.Name, prop);
            }

            ResolveComponentDelegateProperties();

            UClass? superStruct = GeneratedClass;
            FPackageIndex currentPackageIndex = GeneratedClass.SuperStruct;
            while (superStruct.SuperStruct.TryLoad<UClass>(out superStruct) && superStruct != null)
            {
                if (superStruct is UScriptClass)
                {
                    if (settings != null! &&
                        settings.Signatures.TryFindProperties(currentPackageIndex, out var properties))
                    {
                        foreach (var prop in properties!)
                        {
                            if (ClassDefaultObject != null)
                                prop.SetPropertyDefaults(ClassDefaultObject);
                            ParentProperties.Add(prop);
                        }
                        
                    }

                    return;
                }
                
                currentPackageIndex = superStruct.SuperStruct;
                
                foreach (var prop in GetStructProperties(superStruct))
                {
                    if (ClassDefaultObject != null)
                        prop.SetPropertyDefaults(ClassDefaultObject);
                    ParentProperties.Add(prop);
                }
            }
            
        }

        private void ResolveComponentDelegateProperties()
        {
            for (int i = 0; i < ComponentDelegates.Count; i++)
            {
                var data = ComponentDelegates[i];
                PropertyData? componentProp = LoadedProperties.GetValueOrDefault(data.ComponentName)
                    ?? ParentProperties.FirstOrDefault(o => o.Name.Equals(data.ComponentName, StringComparison.OrdinalIgnoreCase));
                if (componentProp?.PropertyClassPackageIndex is { IsNull: false } componentIndex)
                {
                    try
                    {
                        UClass? componentClass = componentIndex.ResolvedObject?.Object?.Value as UClass ?? componentIndex.Load<UClass>();
                        if (componentClass != null)
                        {
                            data.ComponentClassPath = componentClass.GetPathName();
                            data.DelegateProperty = GetStructProperties(componentClass)
                                .FirstOrDefault(o => o.Name.Equals(data.DelegateName, StringComparison.OrdinalIgnoreCase));
                        }
                    }
                    catch
                    {
                        // ignore unresolvable components/delegates
                    }
                }
                ComponentDelegates[i] = data;
            }
        }
    }

    public class AssetIsNotBlueprintException : Exception
    {
        public AssetIsNotBlueprintException() : base("Asset is not blueprint") { }
    }
}
