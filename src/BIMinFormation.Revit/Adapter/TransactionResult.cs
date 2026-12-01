using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using BIMinFormation.Ids;

namespace BIMinFormation.Revit.Adapter
{
    /// <summary>
    /// Commits a plugin transaction and says when Revit undid it. Revit checks some changes only when the transaction ends
    /// (an element of a model group changed outside Edit Group, for instance) and then rolls back everything, after its own
    /// error window; the plugin used to report the values as written. The error messages are kept for the summary.
    /// </summary>
    public static class TransactionResult
    {
        private sealed class Recorder : IFailuresPreprocessor
        {
            public readonly List<string> Errors = new List<string>();

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                foreach (var failure in accessor.GetFailureMessages())
                {
                    if (failure.GetSeverity() != FailureSeverity.Warning)
                    {
                        Errors.Add(failure.GetDescriptionText() + " (" + failure.GetFailingElementIds().Count + Tr.T(" elemento(s))"));
                    }
                }

                return FailureProcessingResult.Continue; // Revit shows its window as usual
            }
        }

        /// <summary>Records the errors Revit raises when the transaction ends; call right after <c>Start</c>.</summary>
        public static object Watch(Transaction transaction)
        {
            var recorder = new Recorder();
            var options = transaction.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(recorder);
            transaction.SetFailureHandlingOptions(options);
            return recorder;
        }

        /// <summary>Commits; <c>null</c> when Revit kept the changes, otherwise why nothing was written.</summary>
        public static string? Commit(Transaction transaction, object watch)
        {
            var status = transaction.Commit();
            if (status == TransactionStatus.Committed) return null;
            var errors = ((Recorder)watch).Errors.Distinct().ToList();
            return Tr.T("O Revit desfez a gravação inteira (nada foi gravado)")
                   + (errors.Count > 0 ? ": " + string.Join("; ", errors.Take(5)) : " (" + status + ")");
        }
    }
}
