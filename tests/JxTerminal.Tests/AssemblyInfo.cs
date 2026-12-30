using Microsoft.VisualStudio.TestTools.UnitTesting;

// Static singletons (DataStore, settings, the reactive dispatcher) are shared within the process,
// so tests must run sequentially.
[assembly: DoNotParallelize]
