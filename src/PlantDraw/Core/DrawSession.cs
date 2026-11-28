using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace PlantDraw.Core
{
    /// <summary>One committed segment (and any fittings placed with it), remembered so it can be undone cleanly.</summary>
    public sealed class CreatedSegment
    {
        public ElementId ElementId { get; set; } = ElementId.InvalidElementId;
        public ElementId SketchPlaneId { get; set; } = ElementId.InvalidElementId;
        public List<ElementId> FittingIds { get; } = new List<ElementId>();
        public ElementId TrimmedPreviousElementId { get; set; } = ElementId.InvalidElementId;
        public XYZ StartPoint { get; set; } = XYZ.Zero;
        public XYZ EndPoint { get; set; } = XYZ.Zero;
        public double Length { get; set; }
        public string Kind { get; set; }
    }

    /// <summary>
    /// Per-document drawing state: where the pen currently is, active connector/chain state,
    /// what has been drawn, and how the compass maps onto this document's north.
    /// </summary>
    public sealed class DrawSession
    {
        private readonly List<CreatedSegment> _created = new List<CreatedSegment>();
        private readonly Dictionary<string, ElementId> _planeCache = new Dictionary<string, ElementId>();

        public DrawSession(Document document)
        {
            Document = document;
        }

        public Document Document { get; }

        public XYZ Anchor { get; private set; } = XYZ.Zero;

        public bool HasAnchor { get; private set; }

        /// <summary>Element at the current anchor whose connector will be auto-joined on the next segment.</summary>
        public ElementId ActiveChainElementId { get; private set; } = ElementId.InvalidElementId;

        /// <summary>True when the anchor lies along the body of an existing pipe/duct for a Tee/Takeoff branch.</summary>
        public bool ActiveAnchorIsBranch { get; private set; }

        /// <summary>Short label when the anchor is snapped to an existing MEP connector/curve.</summary>
        public string ActiveSnapSummary { get; private set; }

        public double TotalLength { get; private set; }

        public int SegmentCount
        {
            get { return _created.Count; }
        }

        public int FittingCount
        {
            get
            {
                int total = 0;
                foreach (CreatedSegment seg in _created)
                {
                    total += seg.FittingIds.Count;
                }

                return total;
            }
        }

        public bool FlipTrueNorth { get; set; }

        public IDictionary<string, ElementId> PlaneCache
        {
            get { return _planeCache; }
        }

        public void SetAnchor(XYZ point)
        {
            Anchor = new XYZ(point.X, point.Y, point.Z);
            HasAnchor = true;
            ActiveChainElementId = ElementId.InvalidElementId;
            ActiveAnchorIsBranch = false;
            ActiveSnapSummary = null;
        }

        public void SetConnectorAnchor(ConnectorSnapInfo snap)
        {
            if (snap == null)
            {
                return;
            }

            Anchor = new XYZ(snap.Point.X, snap.Point.Y, snap.Point.Z);
            HasAnchor = true;
            ActiveChainElementId = snap.HostElementId ?? ElementId.InvalidElementId;
            ActiveAnchorIsBranch = snap.IsBranchOnCurve;
            ActiveSnapSummary = snap.Summary;
        }

        public void AdvanceChain(XYZ endPoint, ElementId createdElementId)
        {
            Anchor = new XYZ(endPoint.X, endPoint.Y, endPoint.Z);
            HasAnchor = true;
            ActiveChainElementId = createdElementId ?? ElementId.InvalidElementId;
            ActiveAnchorIsBranch = false;
            ActiveSnapSummary = null;
        }

        public void ClearAnchor()
        {
            HasAnchor = false;
            ActiveChainElementId = ElementId.InvalidElementId;
            ActiveAnchorIsBranch = false;
            ActiveSnapSummary = null;
        }

        public void RegisterSegment(SegmentResult result)
        {
            if (result == null || result.ElementId == ElementId.InvalidElementId)
            {
                return;
            }

            CreatedSegment record = new CreatedSegment
            {
                ElementId = result.ElementId,
                SketchPlaneId = result.SketchPlaneId,
                TrimmedPreviousElementId = result.TrimmedPreviousElementId ?? ElementId.InvalidElementId,
                StartPoint = result.StartPoint ?? XYZ.Zero,
                EndPoint = result.EndPoint ?? XYZ.Zero,
                Length = result.Length,
                Kind = result.Kind
            };

            if (result.FittingIds != null && result.FittingIds.Count > 0)
            {
                record.FittingIds.AddRange(result.FittingIds);
            }

            _created.Add(record);
            TotalLength += result.Length;
        }

        /// <summary>
        /// Ensures the active 3D view has a work plane before calling <c>Selection.PickPoint</c>,
        /// preventing Revit's "No work plane set in current view" exception in fresh 3D views.
        /// </summary>
        public void EnsureWorkPlaneForPick(View view)
        {
            if (Document == null || !Document.IsValidObject || view == null || !view.IsValidObject)
            {
                return;
            }

            if (!(view is View3D))
            {
                return;
            }

            try
            {
                if (view.SketchPlane != null && view.SketchPlane.IsValidObject)
                {
                    return;
                }
            }
            catch
            {
                // Proceed to assign a default horizontal plane.
            }

            XYZ origin = HasAnchor ? Anchor : DefaultAnchor(Document, view, null);
            TransactionGuard(() =>
            {
                bool created;
                SketchPlane plane = WorkPlaneFactory.Resolve(
                    Document,
                    origin,
                    XYZ.BasisX,
                    PlaneMode.XY,
                    _planeCache,
                    out created);
                view.SketchPlane = plane;
            }, "Plant Draw - set pick work plane");
        }

        /// <summary>Removes the last segment (and any elbow/fitting placed with it) and restores the anchor.</summary>
        public string UndoLast()
        {
            if (_created.Count == 0)
            {
                return "Nothing to undo yet.";
            }

            CreatedSegment last = _created[_created.Count - 1];
            _created.RemoveAt(_created.Count - 1);

            TransactionGuard(() =>
            {
                // Delete fittings first so the previous segment's connector is freed cleanly.
                foreach (ElementId fitId in last.FittingIds)
                {
                    if (fitId != null && fitId != ElementId.InvalidElementId && Document.GetElement(fitId) != null)
                    {
                        Document.Delete(fitId);
                    }
                }

                if (last.ElementId != null && last.ElementId != ElementId.InvalidElementId && Document.GetElement(last.ElementId) != null)
                {
                    Document.Delete(last.ElementId);
                }

                if (last.TrimmedPreviousElementId != null && last.TrimmedPreviousElementId != ElementId.InvalidElementId)
                {
                    MepConnectorHelper.RestoreTrimmedEndpoint(Document, last.TrimmedPreviousElementId, last.StartPoint);
                }
            }, "Plant Draw - undo segment");

            TotalLength = Math.Max(0.0, TotalLength - last.Length);

            if (_created.Count > 0)
            {
                CreatedSegment prev = _created[_created.Count - 1];
                Anchor = new XYZ(prev.EndPoint.X, prev.EndPoint.Y, prev.EndPoint.Z);
                HasAnchor = true;
                ActiveChainElementId = prev.ElementId;
                ActiveAnchorIsBranch = false;
                ActiveSnapSummary = null;
            }
            else
            {
                Anchor = new XYZ(last.StartPoint.X, last.StartPoint.Y, last.StartPoint.Z);
                HasAnchor = true;
                ActiveChainElementId = ElementId.InvalidElementId;
                ActiveAnchorIsBranch = false;
                ActiveSnapSummary = null;
            }

            string fittingSuffix = last.FittingIds.Count > 0 ? " (and fitting)" : string.Empty;
            return string.Format("Removed the last {0}{1}.", last.Kind ?? "segment", fittingSuffix);
        }

        /// <summary>Deletes everything this session created.</summary>
        public string ClearAll()
        {
            if (_created.Count == 0 && _planeCache.Count == 0)
            {
                ClearAnchor();
                return "Nothing to clear.";
            }

            int count = _created.Count;
            List<CreatedSegment> segments = new List<CreatedSegment>(_created);

            TransactionGuard(() =>
            {
                foreach (CreatedSegment segment in segments)
                {
                    foreach (ElementId fitId in segment.FittingIds)
                    {
                        if (fitId != null && fitId != ElementId.InvalidElementId && Document.GetElement(fitId) != null)
                        {
                            Document.Delete(fitId);
                        }
                    }

                    if (segment.ElementId != null && segment.ElementId != ElementId.InvalidElementId && Document.GetElement(segment.ElementId) != null)
                    {
                        Document.Delete(segment.ElementId);
                    }
                }

                // Helper sketch planes are removed last: deleting them earlier can take hosted curves with them.
                foreach (KeyValuePair<string, ElementId> entry in _planeCache.ToList())
                {
                    if (entry.Value != ElementId.InvalidElementId && Document.GetElement(entry.Value) is SketchPlane)
                    {
                        Document.Delete(entry.Value);
                    }
                }
            }, "Plant Draw - clear");

            _created.Clear();
            _planeCache.Clear();
            TotalLength = 0.0;
            ClearAnchor();

            return string.Format("Cleared {0} segment(s).", count);
        }

        private void TransactionGuard(Action body, string name)
        {
            if (Document == null || !Document.IsValidObject)
            {
                return;
            }

            Tx.Run(Document, name, body);
        }

        /// <summary>Rotation of project north from true north, in radians (0 when unavailable).</summary>
        public double GetProjectAngleRadians()
        {
            try
            {
                ProjectLocation location = Document.ActiveProjectLocation;
                if (location == null)
                {
                    return 0.0;
                }

                ProjectPosition position = location.GetProjectPosition(XYZ.Zero);
                return position == null ? 0.0 : position.Angle;
            }
            catch
            {
                return 0.0;
            }
        }

        public FrameBasis BuildFrame(CompassFrame frame, View view)
        {
            switch (frame)
            {
                case CompassFrame.TrueNorth:
                    return FrameBasis.FromTrueNorth(GetProjectAngleRadians(), FlipTrueNorth);

                case CompassFrame.View:
                    View3D view3D = view as View3D;
                    if (view3D != null)
                    {
                        try
                        {
                            ViewOrientation3D orientation = view3D.GetOrientation();
                            XYZ right = Vec.Cross(orientation.ForwardDirection, orientation.UpDirection);
                            return FrameBasis.FromView(right, orientation.UpDirection, orientation.ForwardDirection);
                        }
                        catch
                        {
                            return FrameBasis.World;
                        }
                    }

                    return FrameBasis.World;

                default:
                    return FrameBasis.World;
            }
        }

        /// <summary>Best guess for a start point before the user picks one.</summary>
        public static XYZ DefaultAnchor(Document document, View view, ICollection<ElementId> selection)
        {
            XYZ fromSelection = AnchorFromSelection(document, view, selection);
            if (fromSelection != null)
            {
                return fromSelection;
            }

            Level level = SegmentFactory.FindLevel(document, XYZ.Zero);
            if (level != null)
            {
                return new XYZ(0.0, 0.0, level.ProjectElevation);
            }

            return XYZ.Zero;
        }

        /// <summary>Start point taken from the current selection (open MEP connector, element location, or bounding box centre).</summary>
        public static XYZ AnchorFromSelection(Document document, View view, ICollection<ElementId> selection)
        {
            if (document == null || !document.IsValidObject || selection == null || selection.Count == 0)
            {
                return null;
            }

            foreach (ElementId id in selection)
            {
                Element element = document.GetElement(id);
                if (MepConnectorHelper.TrySnapElement(document, element, null, LengthDisplay.Millimeters, out ConnectorSnapInfo snap))
                {
                    return snap.Point;
                }

                XYZ point = AnchorFromElement(element, view);
                if (point != null)
                {
                    return point;
                }
            }

            return null;
        }

        public static XYZ AnchorFromElement(Element element, View view)
        {
            if (element == null)
            {
                return null;
            }

            Location location = element.Location;
            LocationPoint point = location as LocationPoint;
            if (point != null)
            {
                return point.Point;
            }

            LocationCurve curve = location as LocationCurve;
            if (curve != null && curve.Curve != null)
            {
                return curve.Curve.GetEndPoint(1);
            }

            if (view != null)
            {
                try
                {
                    BoundingBoxXYZ box = element.get_BoundingBox(view);
                    if (box != null)
                    {
                        return new XYZ(
                            (box.Min.X + box.Max.X) * 0.5,
                            (box.Min.Y + box.Max.Y) * 0.5,
                            (box.Min.Z + box.Max.Z) * 0.5);
                    }
                }
                catch
                {
                    return null;
                }
            }

            return null;
        }
    }
}
