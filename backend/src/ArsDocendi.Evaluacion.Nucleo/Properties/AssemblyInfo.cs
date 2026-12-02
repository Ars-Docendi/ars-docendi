using System.Runtime.CompilerServices;

// The help axis is built over the help module's internal types (snapshot, lane, floor), so its
// loaders and runners expose them through internal members. The tests and the evaluator
// executable (outside the solution) compose them.
[assembly: InternalsVisibleTo("ArsDocendi.IntegrationTests")]
[assembly: InternalsVisibleTo("ArsDocendi.Evaluacion")]
