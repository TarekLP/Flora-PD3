using CUE4Parse.UE4.Kismet;
using System.Collections.Generic;

namespace FModel.BlueprintGraph.Nodes
{
    internal class K2Node_InputAxisEvent : K2Node_Event
    {
        public readonly string InputAxisName;
        public readonly string RawInputAxisName;
        
        public K2Node_InputAxisEvent(string funcName, string axisName, List<GraphPin> parms, KismetExpression? instr, string? rawAxisName = null) : base(funcName, parms,
            instr)
        {
            Name = axisName;
            InputAxisName = axisName;
            RawInputAxisName = string.IsNullOrEmpty(rawAxisName) || rawAxisName == "None" ? axisName : rawAxisName;
        }
    }
}
