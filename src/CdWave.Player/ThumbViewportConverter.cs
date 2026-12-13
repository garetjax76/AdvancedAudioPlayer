using System.Globalization;
using System.Windows.Data;

namespace CdWave.Player;

/// <summary>
/// Lunghezza minima del cursore delle barre di scorrimento, senza tagliarlo.
/// <para>
/// Il cursore è lungo <c>binario × visibile / (intervallo + visibile)</c>: con elenchi lunghi diventa di pochi pixel.
/// Dare al cursore una dimensione minima non basta, perché la barra lo dispone comunque nello spazio calcolato
/// e lo taglia. Qui invece si passa alla barra una "porzione visibile" un po' più grande, quanto basta perché il
/// cursore venga lungo almeno <c>ConverterParameter</c> pixel: la barra lo dispone intero e i valori restano esatti
/// (va comunque da 0 al massimo).
/// </para>
/// Valori: ViewportSize, Maximum, Minimum, lunghezza della barra (ActualHeight o ActualWidth).
/// </summary>
public sealed class ThumbViewportConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 4 || values[0] is not double viewport || values[1] is not double maximum
            || values[2] is not double minimum || values[3] is not double length)
            return values.Length > 0 && values[0] is double v ? v : 0.0;

        double minThumb = parameter is string text && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double p) ? p : 28;
        double range = maximum - minimum;
        if (double.IsNaN(viewport) || range <= 0 || length <= minThumb * 2)
            return viewport;

        double needed = minThumb * range / (length - minThumb);
        return Math.Max(viewport, needed);
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
