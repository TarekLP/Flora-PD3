using CUE4Parse.UE4.Kismet;
using System.Collections.Generic;
using static FModel.BlueprintGraph.Engine.EngineBPData;
using static FModel.BlueprintGraph.Engine.Utils;

namespace FModel.BlueprintGraph.Nodes
{
    internal class K2Node_MakeStruct : BPNode
    {
        public readonly string StructName;
        public readonly string StructPath;

        public K2Node_MakeStruct(string StructName, string StructPath, List<GraphPin> Pins, KismetExpression Instr) : base($"Make {StructName}", Instr)
        {
            MakePins(false, false);
            this.StructName = StructName;
            this.StructPath = StructPath;

            GraphPinType outputType = MakePinType(PinType.Struct);
            if (!string.IsNullOrEmpty(StructPath))
                outputType.PinSubCategoryObject = StructPath;
            GraphPin CaseExec = new GraphPin("Return Value", Engine.EngineEnums.EEdGraphPinDirection.EGPD_Output, outputType);
            AddOutputPin(CaseExec);

            foreach (GraphPin pin in Pins)
            {
                AddInputPin(pin);
            }
        }
    }
}
