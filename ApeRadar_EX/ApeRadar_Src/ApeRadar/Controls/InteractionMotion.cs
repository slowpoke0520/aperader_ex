using System;
using System.Windows;

namespace ApeRadar.Controls
{
    public static class InteractionMotion
    {
        // WPF's custom storyboards don't automatically follow Windows' animation preference.
        private static Duration DurationFor(int milliseconds) =>
            TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast ? milliseconds : 0);

        public static Duration Hover => DurationFor(90);
        public static Duration Settle => DurationFor(140);
    }
}
