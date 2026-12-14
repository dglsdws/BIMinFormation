using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using BIMinFormation.Ids;
using BIMinFormation.Revit.Services;

namespace BIMinFormation.Revit.UI
{
    /// <summary>
    /// Project tab of the Data window (IfcProject): the fields of the IfcProject (<see cref="FieldsPanel"/>), written to
    /// Project Information (one undo step); the model is not saved. Project Information is not selected in a view, so there
    /// is no selection to follow.
    /// </summary>
    internal sealed class ProjectPage : DataPage
    {
        private readonly Document _document;
        private PluginContext _context;
        private readonly FieldsPanel _panel;

        internal override FieldsPanel Fields => _panel;

        internal int LineCount => _panel.LineCount;

        /// <summary>Failures of the last Apply (tests: the window not shown does not open message boxes).</summary>
        internal IReadOnlyList<string> LastFailures => _panel.LastFailures;

        internal string HeaderText => _panel.HeaderText;

        /// <summary>The situation shown for an IFC name (tests).</summary>
        internal string SituationOf(string ifc) => _panel.SituationOf(ifc);

        /// <summary>Types a value as the user would (tests).</summary>
        internal void TypeValue(string ifc, string value) => _panel.TypeValue(ifc, value);

        public ProjectPage(IfcDataForm host, Document document, PluginContext context, string parametersFile)
            : base(host)
        {
            _document = document;
            _context = context;
            _panel = new FieldsPanel(document, context, parametersFile, _ => ProjectService.Build(_document, _context),
                Tr.T("Grava nos campos de Gerenciar → Informações do projeto, que o exportador lê."), CloseButton());
            _panel.Runner = Run;
            _panel.ContextChanged = LinksSaved;
            Controls.Add(_panel);
            _panel.ShowSummaryLine(true); // no list here: the situation and the legend above the fields (plan, I.10 F2)
            _panel.PendingChanged += pending => Host.UpdateTabTitle(this, pending); // plan, I.18 lot X5
            _panel.Show(ProjectService.Build(document, context));
        }

        /// <summary>Writes what changed and reads the project again.</summary>
        internal void Apply() => _panel.Apply();

        /// <summary>The model changed with the window open (the user, Ctrl+Z): read again, keeping what was typed.</summary>
        internal override void Rebuild() => _panel.Show(ProjectService.Build(_document, _context), null, keepTyped: true);

        internal override IReadOnlyCollection<ElementId> SelectedIds() => Array.Empty<ElementId>();

        internal override void SetContext(PluginContext context)
        {
            _context = context;
            _panel.SetContext(context);
        }
    }
}
