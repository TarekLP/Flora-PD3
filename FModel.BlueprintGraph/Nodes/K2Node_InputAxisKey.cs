using CUE4Parse.UE4.Kismet;
using System.Collections.Generic;

namespace FModel.BlueprintGraph.Nodes
{
    internal class K2Node_InputAxisKey : K2Node_Event
    {
        public readonly string AxisKeyName;

        public K2Node_InputAxisKey(string FuncName, string axisName, List<GraphPin> Parms, KismetExpression Instr, string? axisKeyName = null) : base(FuncName, Parms,
            Instr)
        {
            Name = axisName;
            AxisKeyName = string.IsNullOrEmpty(axisKeyName) || axisKeyName == "None" ? axisName : axisKeyName;
        }
    }
}
