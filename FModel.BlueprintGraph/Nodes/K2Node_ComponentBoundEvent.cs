using CUE4Parse.UE4.Kismet;
using System.Collections.Generic;
using FModel.BlueprintGraph.Engine;
using static FModel.BlueprintGraph.Engine.EngineBPData;

namespace FModel.BlueprintGraph.Nodes
{
    internal class K2Node_ComponentBoundEvent : K2Node_Event
    {
        public readonly string ComponentName;
        public readonly string DelegateName;
        public readonly string ComponentClassPath;
        public readonly PropertyData? DelegateProperty;

        public K2Node_ComponentBoundEvent(string funcName, ComponentDelegateData data, List<GraphPin> parms, KismetExpression? instr) : base(funcName, parms, instr)
        {
            ComponentName = data.ComponentName;
            DelegateName = data.DelegateName;
            ComponentClassPath = data.ComponentClassPath ?? "";
            DelegateProperty = data.DelegateProperty;
            Name = $"{data.DelegateName} ({data.ComponentName})";
        }
    }
}
