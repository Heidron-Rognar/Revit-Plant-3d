using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace PlantDraw.Core
{
    /// <summary>Transaction helpers with warning handling that keeps routing sessions alive.</summary>
    public static class Tx
    {
        public static void Run(Document document, string name, Action body, bool silentRollbackOnError = false)
        {
            if (document == null)
            {
                throw new InvalidOperationException("No document is available.");
            }

            if (document.IsReadOnly)
            {
                throw new InvalidOperationException("This document is read-only (worksharing or a central file in use).");
            }

            using (Transaction transaction = new Transaction(document, name))
            {
                FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
                WarningSink sink = new WarningSink(silentRollbackOnError);
                options.SetFailuresPreprocessor(sink);
                options.SetClearAfterRollback(true);
                transaction.SetFailureHandlingOptions(options);

                transaction.Start();
                try
                {
                    body();

                    TransactionStatus status = transaction.Commit();
                    if (status == TransactionStatus.RolledBack)
                    {
                        string detail = string.IsNullOrWhiteSpace(sink.FirstErrorMessage)
                            ? "Revit rolled the change back. Check the model routing preferences or dimensions."
                            : sink.FirstErrorMessage;
                        throw new InvalidOperationException(detail);
                    }

                    if (status != TransactionStatus.Committed)
                    {
                        throw new InvalidOperationException("Revit did not commit the change (" + status + ").");
                    }
                }
                catch
                {
                    try
                    {
                        if (transaction.GetStatus() == TransactionStatus.Started)
                        {
                            transaction.RollBack();
                        }
                    }
                    catch
                    {
                        // Nothing useful to do - the transaction is already finished.
                    }

                    throw;
                }
            }
        }
    }

    /// <summary>
    /// Deletes warnings so benign "not connected" messages never interrupt 3D routing.
    /// Optionally rolls back silently on Revit failure errors (used for auto-fitting attempts).
    /// </summary>
    public sealed class WarningSink : IFailuresPreprocessor
    {
        private readonly bool _rollbackOnError;

        public WarningSink(bool rollbackOnError = false)
        {
            _rollbackOnError = rollbackOnError;
        }

        public string FirstErrorMessage { get; private set; }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
        {
            IList<FailureMessageAccessor> failures = failuresAccessor.GetFailureMessages();
            if (failures == null || failures.Count == 0)
            {
                return FailureProcessingResult.Continue;
            }

            bool hasError = false;
            foreach (FailureMessageAccessor failure in failures)
            {
                FailureSeverity severity = failure.GetSeverity();
                if (severity == FailureSeverity.Warning)
                {
                    failuresAccessor.DeleteWarning(failure);
                }
                else if (severity >= FailureSeverity.Error)
                {
                    hasError = true;
                    if (string.IsNullOrEmpty(FirstErrorMessage))
                    {
                        try
                        {
                            FirstErrorMessage = failure.GetDescriptionText();
                        }
                        catch
                        {
                            FirstErrorMessage = null;
                        }
                    }
                }
            }

            if (hasError && _rollbackOnError)
            {
                return FailureProcessingResult.ProceedWithRollBack;
            }

            return FailureProcessingResult.Continue;
        }
    }
}
