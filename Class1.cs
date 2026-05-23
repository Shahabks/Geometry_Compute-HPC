using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace DacCompute
{
    public class StateManager
    {
        // The lock object ensures thread safety
        private readonly object _lock = new object();
        
        // High-frequency members separated for better performance
        private volatile bool _isBusy;
        private double _progress;
        private Dictionary<string, object> _state;

        public StateManager()
        {
            Reset();
        }

        public void Reset()
        {
            lock (_lock)
            {
                _isBusy = false;
                _progress = 0.0;
                _state = new Dictionary<string, object>
                {
                    { "busy", false },
                    { "progress", 0.0 },
                    { "status_message", "Idle" },
                    { "result", null },
                    { "error", null }
                };
            }
        }

        public Dictionary<string, object> GetState()
        {
            lock (_lock)
            {
                // Return a copy to prevent cross-thread enumeration errors
                return new Dictionary<string, object>(_state);
            }
        }

        public void Update(string key, object value)
        {
            lock (_lock)
            {
                if (key == "busy") _isBusy = (bool)value;
                else if (key == "progress") _progress = (double)value;
                else _state[key] = value;
            }
        }

        public bool IsBusy()
        {
            return _isBusy;
        }

        public double GetProgress()
        {
            return _progress;
        }
    }

    public class AsyncRunner
    {
        public StateManager State { get; private set; }

        public AsyncRunner()
        {
            State = new StateManager();
        }

        // Accepts any void method that takes a StateManager as a parameter
        public bool Run(Func<StateManager, Task> targetFunc)
        {
            if (State.IsBusy()) return false; // Prevent concurrent runs

            State.Reset();
            State.Update("busy", true);
            State.Update("status_message", "Starting...");

            // Push to background thread
            Task.Run(async () =>
            {
                try
                {
                    await targetFunc(State); // Execute the heavy agnostic logic

                    // Mark complete if the user function didn't throw an error
                    State.Update("busy", false);
                    State.Update("progress", 100.0);
                    State.Update("status_message", "Complete");
                }
                catch (Exception ex)
                {
                    State.Update("busy", false);
                    State.Update("status_message", "Error Occurred");
                    State.Update("error", ex.ToString());
                }
            });

            return true;
        }

        // Maintain backward compatibility for synchronous actions
        public bool Run(Action<StateManager> targetFunc)
        {
            return Run(state => 
            {
                targetFunc(state);
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>
    /// Custom delegate to support Span<T> as a parameter, as Action<T> does not support ref structs.
    /// </summary>
    public delegate void HpcWorkDelegate(int index, Span<double> buffer);

    /// <summary>
    /// HPC Extension: Optimized for L1/L2 Cache and Memory Management
    /// </summary>
    public static class HpcEngine
    {
        // Cache line padding (typically 64 bytes) to prevent False Sharing in L1/L2
        [StructLayout(LayoutKind.Explicit, Size = 64)]
        public struct ThreadSafeProgress
        {
            [FieldOffset(0)]
            public double Value;
        }

        /// <summary>
        /// Executes a parallel workload with dynamic memory pooling and cache considerations.
        /// </summary>
        public static async Task RunParallelOptimized(
            int iterations, 
            HpcWorkDelegate work, 
            StateManager state)
        {
            state.Update("busy", true);
            state.Update("status_message", "HPC Parallel Execution Started");

            try
            {
                await Task.Run(() =>
                {
                    // Thread-local storage for buffers to prevent race conditions while utilizing ArrayPool
                    Parallel.For(0, iterations, 
                        new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, 
                        () => ArrayPool<double>.Shared.Rent(1024),
                        (i, loopState, buffer) =>
                    {
                        // Span provides L1-cache-friendly contiguous memory access within a thread-local buffer
                        work(i, buffer.AsSpan(0, 1024));

                        if (i % (iterations / 10 + 1) == 0)
                        {
                            double progress = (double)i / iterations * 100;
                            state.Update("progress", progress);
                        }
                        return buffer;
                    },
                    (buffer) => ArrayPool<double>.Shared.Return(buffer));
                });

                state.Update("progress", 100.0);
                state.Update("status_message", "HPC Complete");
            }
            catch (Exception ex)
            {
                state.Update("error", ex.Message);
            }
            finally
            {
                state.Update("busy", false);
            }
        }
    }

    /// <summary>
    /// Bridge to call the high-performance C++ Native DLL.
    /// </summary>
    public static class NativeBridge
    {
        private const string NativeDllName = "GeometryComputeNative.dll";

        [DllImport(NativeDllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern void RunCompute(int iterations);

        [DllImport(NativeDllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern double GetProgress();

        [DllImport(NativeDllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern bool IsBusy();

        /// <summary>
        /// Starts the native C++ compute and monitors progress via the StateManager.
        /// </summary>
        public static async Task RunNativeComputeAsync(int iterations, StateManager state)
        {
            if (state.IsBusy()) return;

            state.Update("busy", true);
            state.Update("status_message", "Initializing Native C++ Engine...");

            try
            {
                // Trigger the C++ function
                RunCompute(iterations);

                // Poll the C++ state until completion
                while (IsBusy())
                {
                    double currentProgress = GetProgress();
                    state.Update("progress", currentProgress);
                    state.Update("status_message", $"Native Compute: {currentProgress:F1}%");
                    
                    await Task.Delay(50); // Prevent UI/Thread blocking while polling
                }

                state.Update("progress", 100.0);
                state.Update("status_message", "Native Compute Complete");
            }
            catch (Exception ex)
            {
                state.Update("error", $"Native Error: {ex.Message}");
                state.Update("status_message", "Native Compute Failed");
            }
            finally
            {
                state.Update("busy", false);
            }
        }
    }
}