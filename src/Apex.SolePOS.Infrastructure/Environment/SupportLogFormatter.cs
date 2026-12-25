using Apex.SolePOS.Application.Support;
using Serilog.Events;
using Serilog.Formatting;

namespace Apex.SolePOS.Infrastructure.Environment;

/// <summary>
/// Writes the support log (<see cref="SupportLog"/>): the message's wording without its values, so names, numbers and
/// paths never reach the file that a support package contains.
/// </summary>
public sealed class SupportLogFormatter : ITextFormatter
{
    public void Format(LogEvent logEvent, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(output);
        var source = logEvent.Properties.TryGetValue("SourceContext", out var value) && value is ScalarValue { Value: string name } ? name : null;
        output.Write(SupportLog.Entry(logEvent.Timestamp, logEvent.Level.ToString(), source, logEvent.MessageTemplate.Text, logEvent.Exception));
    }
}
