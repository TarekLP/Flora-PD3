using CUE4Parse.UE4.Kismet;
using System.Collections.Generic;
using FModel.BlueprintGraph.Engine;

namespace FModel.BlueprintGraph.Nodes
{
    internal class K2Node_FunctionEntry : BPNode
    {
        public string FunctionName;
        public uint FunctionFlags;
        public List<PropertyData> LocalVariables;

        public K2Node_FunctionEntry(string FuncName, List<GraphPin> Parms, KismetExpression? Instr, uint functionFlags = 0, List<PropertyData>? localVariables = null) : base(FuncName, Instr)
        {
            FunctionName = FuncName;
            FunctionFlags = functionFlags;
            LocalVariables = localVariables ?? [];
            MakePins(false, true, Parms);
        }
    }
}
