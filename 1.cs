#r "C:\Users\shaha\OneDrive\Desktop\DAC_Geometry_HPC\Build_Compute_Engine\Csharp - Copy\DacCompute\DacCompute\bin\Release\net8.0\Geometry-Compute-HPC.dll"
using System;
using System.Collections;
using System.Collections.Generic;
using Rhino;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;
using Grasshopper;
using Grasshopper.Kernel;
using DacCompute; 
using System.Threading.Tasks;

public class Script_Instance : GH_ScriptInstance
{
    private void RunScript(
		bool Run,
		Brep Brep_A,
		List<Brep> Brep_B,
		int EngineType,
		ref object Status,
		ref object Intersection_Results)
    {
        // 1. Initialize the runner if it doesn't exist
        if (_runner == null)
        {
            _runner = new AsyncRunner();
        }

        // 2. Handle the "Off" state
        if (!Run)
        {
            _runner.State.Reset();
            Status = "Idle. Ready to extract cross-sections.";
            Intersection_Results = null;
            return;
        }

        // 3. Validate Inputs
        if (Brep_A == null || Brep_B == null || Brep_B.Count == 0)
        {
            Status = "Inputs missing. Connect Target and Cutter List.";
            return;
        }

        // 4. State via our Engine
        var currentState = _runner.State.GetState();

        if ((bool)currentState["busy"])
        {
            // Update UI and loop the solution.
            Status = $"[{currentState["progress"]:F1}%] {currentState["status_message"]}";
            Component.ExpireSolution(true); 
        }
        else if (currentState["result"] != null)
        {
            // Push data to output
            Status = currentState["status_message"].ToString();
            Intersection_Results = currentState["result"];
        }
        else if (currentState["error"] != null)
        {
            // Exception
            Status = "Error: " + currentState["error"].ToString();
        }
        else
        {
            // 5. PREPARE DATA
            Brep safeTarget = Brep_A.DuplicateBrep();
            List<Brep> safeCutters = new List<Brep>();
            foreach(Brep b in Brep_B)
            {
                if (b != null) safeCutters.Add(b.DuplicateBrep());
            }

            // Get tolerance
            double tol = RhinoDoc.ActiveDoc.ModelAbsoluteTolerance;

            // 6. START ENGINE
            if (EngineType == 0) // Original Single-Threaded
            {
                _runner.Run(state => BackgroundCrossSection(state, safeTarget, safeCutters, tol));
            }
            else if (EngineType == 1) // HPC Multithreaded C#
            {
                _runner.Run(async state => {
                    List<Curve> hpcResults = new List<Curve>();
                    await HpcEngine.RunParallelOptimized(safeCutters.Count, (i, buffer) => {
                        // Use the SlicingWorker to process geometry in parallel
                        SlicingWorker(i, state, safeTarget, safeCutters, tol, hpcResults); 
                    }, state);
                    
                    state.Update("result", hpcResults);
                    state.Update("status_message", $"HPC Done: {hpcResults.Count} curves found.");
                });
            }
            else if (EngineType == 2) // Native C++ DLL
            {
                _runner.Run(async state => {
                    await NativeBridge.RunNativeComputeAsync(1000, state);
                });
            }
            
            Status = "Starting Background Slicing...";
            Component.ExpireSolution(true); 
        }
    }

    // <Custom> 

    // Field persists across recalculations 
    private AsyncRunner _runner;

    // Reusable worker for slicing logic
    private void SlicingWorker(int i, StateManager state, Brep target, List<Brep> cutters, double tolerance, List<Curve> results)
    {
        Brep cutter = cutters[i];
        if (cutter == null) return;

        Curve[] intersectionCurves;
        Point3d[] intersectionPoints;
        bool success = Intersection.BrepBrep(target, cutter, tolerance, out intersectionCurves, out intersectionPoints);

        if (success && intersectionCurves != null)
        {
            lock(results) // Ensure thread safety when adding to the shared list
            {
                foreach (Curve crv in intersectionCurves)
                {
                    if (crv != null) results.Add(crv.DuplicateCurve());
                }
            }
        }
    }

    public void BackgroundCrossSection(StateManager state, Brep target, List<Brep> cutters, double tolerance)
    {
        List<Curve> foundCurves = new List<Curve>();
        int closedCount = 0;
        int openCount = 0;
        int total = cutters.Count;

        // Verify target validity 
        if (!target.IsValid) {
            state.Update("status_message", "Fail: Target geometry is invalid.");
            state.Update("result", new List<Curve>());
            return;
        }

        for (int i = 0; i < total; i++)
        {
            state.Update("status_message", $"Slicing layer {i + 1} of {total}...");
            state.Update("progress", ((double)(i + 1) / total) * 100.0);

            Brep cutter = cutters[i];
            if (cutter == null) continue;

            // Perform Surface-to-Surface intersection
            Curve[] intersectionCurves;
            Point3d[] intersectionPoints;
            
            bool success = Intersection.BrepBrep(target, cutter, tolerance, out intersectionCurves, out intersectionPoints);

            if (success && intersectionCurves != null)
            {
                foreach (Curve crv in intersectionCurves)
                {
                    if (crv == null) continue;

                    // Check if it is mathematically closed
                    if (crv.IsClosed)
                    {
                        closedCount++;
                        foundCurves.Add(crv);
                    }
                    else 
                    {
                        // Check for numerical noise
                        double gap = crv.PointAtStart.DistanceTo(crv.PointAtEnd);
                        
                        // If gap is tiny (10x tolerance), force it closed
                        if (gap < tolerance * 10)
                        {
                            Curve closedCrv = crv.DuplicateCurve();
                            if (closedCrv.MakeClosed(tolerance * 11))
                            {
                                closedCount++;
                                foundCurves.Add(closedCrv);
                                continue;
                            }
                        }
                        
                        // Otherwise, it's a genuinely open curve. 
                        // List display.
                        openCount++;
                        foundCurves.Add(crv);
                    }
                }
            }
        }

        // Finalize state and results
        if (foundCurves.Count == 0)
        {
            state.Update("status_message", "Done: No intersection found. Objects may not overlap.");
        }
        else
        {
            state.Update("status_message", $"Done: {closedCount} loops, {openCount} open segments.");
        }

        state.Update("result", foundCurves);
    }

    // </Custom> 
}