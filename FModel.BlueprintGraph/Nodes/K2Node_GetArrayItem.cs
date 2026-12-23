using CUE4Parse.UE4.Kismet;
using static FModel.BlueprintGraph.Engine.EngineEnums;
using static FModel.BlueprintGraph.Engine.EngineBPData;
using static FModel.BlueprintGraph.Engine.Utils;

namespace FModel.BlueprintGraph.Nodes
{
    public class K2Node_GetArrayItem : BPNode
    {
        public GraphPin TargetPin;
        public GraphPin VarPin;
        public GraphPin ArrayPin;
        public GraphPin IndexPin;
        public K2Node_GetArrayItem(GraphPin ArrayPin, GraphPin IndexPin, KismetExpression Instr) : base("GET", Instr)
        {
            HeaderHidden = true;
            ShowNameAsBody = true;
            ArrayPin.SetName("Array");
            IndexPin.SetName("Dimension 1");
            this.ArrayPin = ArrayPin;
            this.IndexPin = IndexPin;
            var outputType = ArrayPin.PinType;
            outputType.ContainerType = EPinContainerType.None;
            // map/array element access keeps the element's own subcategory metadata
            outputType.IsReference = true;
            VarPin = new GraphPin("Output", EEdGraphPinDirection.EGPD_Output, outputType);
            MakePins();
        }

        protected void MakePins()
        {
            AddOutputPin(VarPin);
            AddInputPin(ArrayPin);
            AddInputPin(IndexPin);
        }
    }
}
