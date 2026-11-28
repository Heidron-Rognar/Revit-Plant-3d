# Architecture

## Layering

```
RibbonBuilder / App               ribbon, DocumentClosing + ViewActivated + Idling events
        │
Commands/PadCommands              ribbon entry points (Pad, SnapConnector, PickStart, Undo, Clear)
        │
UI/DirectionPadHost ── UI/DirectionPadWindow (WPF, modeless)
        │                          │
        │                          ├── UI/CompassPad (custom vector compass + X/Y/Z gizmo)
        │                          └── Core/DirectionResolver (pure maths)
        │
Core/PlantDrawRuntime ──── Core/RevitTaskBridge (IExternalEventHandler)
        │
Core/PlantDrawRuntime ── Core/DrawSession (per document)
                              │
                              ├── Core/MepCatalog          (thread-safe system/type/size snapshots)
                              ├── Core/MepConnectorHelper  (snapping, cross-section align, elbows/tees)
                              ├── Core/SegmentFactory      (Pipe, Duct, ModelCurve + TransactionGroup)
                              ├── Core/WorkPlaneFactory    (sketch planes for 3D curves & picking)
                              ├── Core/Tx                  (transactions + failure preprocessor)
                              └── Core/LengthUnits, Vec, ViewChecks
```

`Core` contains zero WPF types — UI communicates with `Core` using plain value snapshots (`MepCatalogSnapshot`, `MepSegmentOptions`, `DirectionRequest`, `ResolvedDirection`).

## Threading & ExternalEvent bridge

A modeless WPF window runs outside any Revit API context:

1. UI actions post an `Action<UIApplication>` to `RevitTaskBridge` and call `ExternalEvent.Raise()`.
2. Revit invokes `RevitTaskBridge.Execute` on its main thread inside a valid API context.
3. Document MEP catalogs (`MepCatalogSnapshot` — piping/duct systems, pipe/duct types, nominal sizes from `RoutingPreferenceManager` and `DuctSizeSettings`) are built once per document (plus on manual *Refresh types*) and cached as plain DTOs so `Idling` refreshes stay lightweight.

## Segment & Auto-Fitting pipeline

`SegmentFactory.CommitSegment` executes inside an assimilated `TransactionGroup`:

1. **Transaction 1 (Create segment)**:
   * **Pipe**: `Pipe.Create(doc, systemTypeId, pipeTypeId, levelId, start, end)` + `RBS_PIPE_DIAMETER_PARAM`.
   * **Duct**: `Duct.Create(doc, systemTypeId, ductTypeId, levelId, start, end)` + `RBS_CURVE_DIAMETER_PARAM` (Round) or `RBS_CURVE_WIDTH_PARAM` / `RBS_CURVE_HEIGHT_PARAM` (Rectangular/Oval).
   * **Model line**: `WorkPlaneFactory.Resolve` + `doc.Create.NewModelCurve`.
2. **Transaction 2 (Auto-connect fitting, optional)**:
   * Runs with `WarningSink(rollbackOnError: true)` so missing fitting families or impossible tight turns roll back *only* the fitting attempt without modal error dialogs and without losing the segment created in Transaction 1.
   * `MepConnectorHelper.ConnectToPrevious` inspects the angle and profile:
     * **Mid-curve branch**: `PlumbingUtils.BreakCurve` / `MechanicalUtils.BreakCurve` + `NewTeeFitting`, or `NewTakeoffFitting` depending on `MEPCurveType.PreferredJunctionType`.
     * **Collinear (`~0°`)**: `NewTransitionFitting` (size change), `NewUnionFitting`, or `Connector.ConnectTo` (equipment port).
     * **Bend (`e.g. 45° / 90°`)**: rotates vertical rectangular/oval ducts around their axis so Width/Height align with the incoming connector, then calls `NewElbowFitting`.
3. **`TransactionGroup.Assimilate()`**: merges both steps into one native Revit Undo item.

## Smart Undo

When Revit places an elbow between Segment 1 and Segment 2, Revit trims Segment 1 back from the corner point. `CreatedSegment` records `FittingIds`, `TrimmedPreviousElementId`, `StartPoint`, and `EndPoint`. On **Undo last**, `DrawSession.UndoLast` deletes the fitting(s) first, deletes Segment 2, restores Segment 1's `LocationCurve` back to the exact corner `StartPoint`, and resets `Anchor` and `ActiveChainElementId` to Segment 1 so routing can immediately continue in a new direction.
