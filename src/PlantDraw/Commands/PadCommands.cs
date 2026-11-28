using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using PlantDraw.Core;
using PlantDraw.UI;

namespace PlantDraw.Commands
{
    internal static class CommandSupport
    {
        public const ObjectSnapTypes SnapTypes =
            ObjectSnapTypes.Endpoints | ObjectSnapTypes.Midpoints | ObjectSnapTypes.Nearest |
            ObjectSnapTypes.Intersections | ObjectSnapTypes.Centers | ObjectSnapTypes.WorkPlaneGrid;

        public static bool TryGetDocument(ExternalCommandData commandData, ref string message, out UIDocument uiDocument)
        {
            uiDocument = null;

            if (commandData == null || commandData.Application == null)
            {
                message = "Revit is not available.";
                return false;
            }

            uiDocument = commandData.Application.ActiveUIDocument;
            if (uiDocument == null)
            {
                message = "Open a document first.";
                return false;
            }

            return true;
        }

        public static DrawSession GetSession(UIDocument uiDocument)
        {
            DrawSession session = PlantDrawRuntime.GetSession(uiDocument.Document);
            if (session != null)
            {
                session.FlipTrueNorth = PlantDrawRuntime.Settings.FlipTrueNorth;
            }

            return session;
        }

        public static void AdoptConnectorSettingsIfEnabled(Document document, ConnectorSnapInfo snap)
        {
            if (snap == null || !PlantDrawRuntime.Settings.MatchConnectorOnSnap)
            {
                return;
            }

            AppSettings settings = PlantDrawRuntime.Settings;
            settings.Kind = snap.SuggestedKind;

            if (snap.SuggestedKind == SegmentKind.Pipe)
            {
                if (snap.SystemTypeId > 0)
                {
                    settings.PipeSystemTypeId = snap.SystemTypeId;
                }

                if (snap.ElementTypeId > 0)
                {
                    settings.PipeTypeId = snap.ElementTypeId;
                }

                if (snap.DiameterFeet > 1e-5)
                {
                    settings.PipeDiameter = LengthUnits.FormatNumber(snap.DiameterFeet, settings.Units);
                }
            }
            else if (snap.SuggestedKind == SegmentKind.Duct)
            {
                if (snap.SystemTypeId > 0)
                {
                    settings.DuctSystemTypeId = snap.SystemTypeId;
                }

                if (snap.ElementTypeId > 0)
                {
                    settings.DuctTypeId = snap.ElementTypeId;
                }
                else if (document != null && document.IsValidObject)
                {
                    // Equipment collar snap: ensure the active DuctType matches the collar's Round/Rect/Oval shape.
                    Autodesk.Revit.DB.Mechanical.DuctType currentType = settings.DuctTypeId > 0
                        ? document.GetElement(new ElementId(settings.DuctTypeId)) as Autodesk.Revit.DB.Mechanical.DuctType
                        : null;

                    if (currentType == null || MepCatalog.ResolveDuctProfile(currentType) != snap.Profile)
                    {
                        foreach (Element elem in new FilteredElementCollector(document).OfClass(typeof(Autodesk.Revit.DB.Mechanical.DuctType)))
                        {
                            if (elem is Autodesk.Revit.DB.Mechanical.DuctType candidate &&
                                MepCatalog.ResolveDuctProfile(candidate) == snap.Profile)
                            {
                                settings.DuctTypeId = candidate.Id.Value;
                                break;
                            }
                        }
                    }
                }

                if (snap.Profile == DuctProfileKind.Round && snap.DiameterFeet > 1e-5)
                {
                    settings.DuctDiameter = LengthUnits.FormatNumber(snap.DiameterFeet, settings.Units);
                }
                else if (snap.WidthFeet > 1e-5 && snap.HeightFeet > 1e-5)
                {
                    settings.DuctWidth = LengthUnits.FormatNumber(snap.WidthFeet, settings.Units);
                    settings.DuctHeight = LengthUnits.FormatNumber(snap.HeightFeet, settings.Units);
                }
            }
        }
    }

    /// <summary>Opens (or focuses) the modeless 3D direction pad.</summary>
    [Transaction(TransactionMode.Manual)]
    public class ShowDirectionPadCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                if (commandData == null || commandData.Application == null)
                {
                    message = "Revit is not available.";
                    return Result.Failed;
                }

                if (!PlantDrawRuntime.IsInitialized)
                {
                    PlantDrawRuntime.Initialize();
                }

                DirectionPadHost.Show(commandData.Application);

                UIDocument uiDocument = commandData.Application.ActiveUIDocument;

                if (uiDocument == null)
                {
                    PlantDrawRuntime.SetStatus("Open a document, then open a 3D view to start drawing.", true);
                }
                else if (!ViewChecks.TryValidate(uiDocument.ActiveView, out string problem))
                {
                    PlantDrawRuntime.SetStatus(problem, true);
                }
                else
                {
                    PlantDrawRuntime.SetStatus("Pick a start point or snap to an MEP connector, choose a direction and press Enter.", false);
                }

                return Result.Succeeded;
            }
            catch (Exception exception)
            {
                message = exception.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>Snaps the anchor onto an existing Pipe, Duct, Fitting, or Equipment connector.</summary>
    [Transaction(TransactionMode.Manual)]
    public class SnapConnectorCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (!PlantDrawRuntime.IsInitialized)
            {
                PlantDrawRuntime.Initialize();
            }

            UIDocument uiDocument;
            if (!CommandSupport.TryGetDocument(commandData, ref message, out uiDocument))
            {
                return Result.Failed;
            }

            if (!ViewChecks.TryValidate(uiDocument.ActiveView, out string problem))
            {
                message = problem;
                return Result.Failed;
            }

            DirectionPadHost.Show(commandData.Application);

            try
            {
                Reference picked = uiDocument.Selection.PickObject(
                    ObjectType.Element,
                    new MepElementSelectionFilter(),
                    "Plant Draw: click an existing Pipe, Duct, Fitting, or Equipment port");

                Element element = uiDocument.Document.GetElement(picked);
                if (!MepConnectorHelper.TrySnapElement(
                        uiDocument.Document,
                        element,
                        picked.GlobalPoint,
                        PlantDrawRuntime.Settings.Units,
                        out ConnectorSnapInfo snap))
                {
                    PlantDrawRuntime.SetStatus("No Piping or HVAC connector was found on that element.", true);
                    return Result.Succeeded;
                }

                DrawSession session = CommandSupport.GetSession(uiDocument);
                if (session != null)
                {
                    session.SetConnectorAnchor(snap);
                    CommandSupport.AdoptConnectorSettingsIfEnabled(uiDocument.Document, snap);
                    DirectionPadHost.ReloadSettingsAndRefresh();
                    PlantDrawRuntime.SetStatus("Snapped to " + snap.Summary + ". Choose a direction and press Enter.", false);
                }

                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (System.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception exception)
            {
                message = "Could not snap to connector: " + exception.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>Sets the anchor from a point picked in the 3D view, then opens the pad.</summary>
    [Transaction(TransactionMode.Manual)]
    public class PickStartPointCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            if (!PlantDrawRuntime.IsInitialized)
            {
                PlantDrawRuntime.Initialize();
            }

            UIDocument uiDocument;
            if (!CommandSupport.TryGetDocument(commandData, ref message, out uiDocument))
            {
                return Result.Failed;
            }

            if (!ViewChecks.TryValidate(uiDocument.ActiveView, out string problem))
            {
                message = problem;
                return Result.Failed;
            }

            DirectionPadHost.Show(commandData.Application);

            try
            {
                DrawSession session = CommandSupport.GetSession(uiDocument);
                if (session != null)
                {
                    session.EnsureWorkPlaneForPick(uiDocument.ActiveView);
                }

                XYZ point = uiDocument.Selection.PickPoint(CommandSupport.SnapTypes, "Plant Draw: pick the start point");
                if (session != null)
                {
                    if (MepConnectorHelper.TryFindOpenConnectorAtPoint(
                            uiDocument.Document,
                            point,
                            0.25,
                            PlantDrawRuntime.Settings.Units,
                            out ConnectorSnapInfo snap))
                    {
                        session.SetConnectorAnchor(snap);
                        CommandSupport.AdoptConnectorSettingsIfEnabled(uiDocument.Document, snap);
                        DirectionPadHost.ReloadSettingsAndRefresh();
                        PlantDrawRuntime.SetStatus("Start snapped to " + snap.Summary + ".", false);
                    }
                    else
                    {
                        session.SetAnchor(point);
                        DirectionPadHost.Refresh();
                        PlantDrawRuntime.SetStatus("Start point set. Pick a direction and press Enter to draw.", false);
                    }
                }

                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (System.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception exception)
            {
                message = "Could not pick a point: " + exception.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>Deletes the last segment drawn with the pad.</summary>
    [Transaction(TransactionMode.Manual)]
    public class UndoLastSegmentCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uiDocument;
            if (!CommandSupport.TryGetDocument(commandData, ref message, out uiDocument))
            {
                return Result.Failed;
            }

            DrawSession session = CommandSupport.GetSession(uiDocument);
            if (session == null)
            {
                message = "Nothing to undo.";
                return Result.Failed;
            }

            try
            {
                string result = session.UndoLast();
                DirectionPadHost.Refresh();
                PlantDrawRuntime.SetStatus(result, false);
                return Result.Succeeded;
            }
            catch (Exception exception)
            {
                message = exception.Message;
                return Result.Failed;
            }
        }
    }

    /// <summary>Deletes every segment created by the pad in this document.</summary>
    [Transaction(TransactionMode.Manual)]
    public class ClearSegmentsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uiDocument;
            if (!CommandSupport.TryGetDocument(commandData, ref message, out uiDocument))
            {
                return Result.Failed;
            }

            DrawSession session = CommandSupport.GetSession(uiDocument);
            if (session == null)
            {
                message = "Nothing to clear.";
                return Result.Failed;
            }

            try
            {
                string result = session.ClearAll();
                DirectionPadHost.Refresh();
                PlantDrawRuntime.SetStatus(result, false);
                return Result.Succeeded;
            }
            catch (Exception exception)
            {
                message = exception.Message;
                return Result.Failed;
            }
        }
    }
}
