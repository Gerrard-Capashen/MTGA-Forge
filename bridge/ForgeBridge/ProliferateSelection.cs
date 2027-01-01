using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Wotc.Mtga.DuelScene.Interactions.SelectN;

namespace ForgeBridge
{
    public static class ProliferateSelection
    {
        private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo Selected = typeof(SelectionWorkflow).GetField("_selectedIds", Fields);

        public static bool RequiresConfirmation(SelectionWorkflow workflow)
        {
            var prompt = workflow.Prompt;
            if (prompt == null || prompt.PromptId != PromptText.ForgeText) return false;
            foreach (var parameter in prompt.Parameters)
                if (parameter.ParameterName == "ForgeChoice" && parameter.StringValue == "Proliferate") return true;
            return false;
        }

        public static void Relabel(SelectionWorkflow workflow)
        {
            if (!RequiresConfirmation(workflow) || !(Selected?.GetValue(workflow) is List<uint> selected) ||
                workflow.Buttons.WorkflowButtons.Count == 0) return;
            // Keep Arena's native submit action, including the deliberate choice of zero.
            var submit = workflow.Buttons.WorkflowButtons[0];
            submit.ButtonText = new MTGALocalizedString
            {
                Key = "DuelScene/ClientPrompt/Submit_N",
                Parameters = new Dictionary<string, string> { ["submitCount"] = selected.Count.ToString(CultureInfo.InvariantCulture) }
            };
        }
    }
}
