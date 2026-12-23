using CUE4Parse.UE4.Kismet;
using System.Collections.Generic;

namespace FModel.BlueprintGraph.Nodes
{
    internal class K2Node_InputKey : K2Node_InputAction
    {
        public readonly string KeyName;

        public K2Node_InputKey(string funcName, string eventName, List<GraphPin> parms, KismetExpression? instr, string? keyName = null) : base(
            funcName, eventName, parms, instr, keyName)
        {
            KeyName = ActionName;
        }
    }
}
