using System;
using System.Windows;
using System.Windows.Threading;

namespace L5ArgentinaLauncher.Views
{
    /// <summary>
    /// Mantiene pegado el borde entre el Buscador (izquierda) y el editor (derecha) después de
    /// acomodarlos lado a lado: achicar uno agranda al otro (ADR-069). Se suelta solo cuando el
    /// usuario mueve, maximiza, minimiza o cierra cualquiera de las dos.
    /// </summary>
    public sealed class SideBySideLink
    {
        private const double Tolerance = 1.5; // redondeo de DIP a píxeles con escala del sistema

        private static SideBySideLink _current;

        private readonly Window _left;
        private readonly Window _right;
        private Rect _leftWas;
        private Rect _rightWas;
        private bool _pending;

        private SideBySideLink(Window left, Window right)
        {
            _left = left;
            _right = right;
            _leftWas = BoundsOf(left);
            _rightWas = BoundsOf(right);
            foreach (var w in new[] { left, right })
            {
                w.SizeChanged += OnSizeChanged;
                w.LocationChanged += OnChanged;
                w.StateChanged += OnChanged;
                w.Closed += OnClosed;
            }
        }

        /// <summary>Acopla dos ventanas recién acomodadas; si había otro par, lo suelta.</summary>
        public static void Couple(Window left, Window right)
        {
            _current?.Release();
            _current = new SideBySideLink(left, right);
        }

        /// <summary>¿Hay un par acoplado?</summary>
        public static bool IsCoupled => _current != null;

        private void Release()
        {
            foreach (var w in new[] { _left, _right })
            {
                w.SizeChanged -= OnSizeChanged;
                w.LocationChanged -= OnChanged;
                w.StateChanged -= OnChanged;
                w.Closed -= OnClosed;
            }
            if (_current == this) _current = null;
        }

        private void OnClosed(object sender, EventArgs e) => Release();

        private void OnSizeChanged(object sender, SizeChangedEventArgs e) => OnChanged(sender, e);

        /// <summary>
        /// Diferido: al arrastrar el borde izquierdo, WPF avisa la posición antes que el tamaño, y
        /// evaluado en el momento un cambio de tamaño parecería un movimiento.
        /// </summary>
        private void OnChanged(object sender, EventArgs e)
        {
            if (_pending) return;
            _pending = true;
            _left.Dispatcher.BeginInvoke(new Action(Evaluate), DispatcherPriority.Input);
        }

        private void Evaluate()
        {
            _pending = false;
            if (_current != this) return;
            if (_left.WindowState != WindowState.Normal || _right.WindowState != WindowState.Normal)
            {
                Release();
                return;
            }
            var left = BoundsOf(_left);
            var right = BoundsOf(_right);
            if (!Follow(_leftWas, left, _rightWas, right, _left.MinWidth, _right.MinWidth,
                        out var newLeft, out var newRight))
            {
                Release();
                return;
            }
            if (newLeft.Width != left.Width) _left.Width = newLeft.Width;
            if (newRight.Left != right.Left) _right.Left = newRight.Left;
            if (newRight.Width != right.Width) _right.Width = newRight.Width;
            _leftWas = newLeft;
            _rightWas = newRight;
        }

        /// <summary>
        /// Qué tamaño le toca a cada una después de un cambio. Devuelve false si el usuario **movió**
        /// una ventana (misma medida, otra posición): ahí quiere separarlas. Una ventana no baja de su
        /// mínimo: si no entra, se superponen, en vez de pelearse con el arrastre del usuario.
        /// </summary>
        public static bool Follow(Rect leftWas, Rect left, Rect rightWas, Rect right,
                                  double leftMin, double rightMin, out Rect newLeft, out Rect newRight)
        {
            newLeft = left;
            newRight = right;
            if (Moved(leftWas, left) || Moved(rightWas, right)) return false;

            if (!Same(leftWas.Right, left.Right))
            {
                var width = Math.Max(rightMin, right.Right - left.Right);
                newRight = new Rect(right.Right - width, right.Top, width, right.Height);
            }
            else if (!Same(rightWas.Left, right.Left))
            {
                newLeft = new Rect(left.Left, left.Top, Math.Max(leftMin, right.Left - left.Left), left.Height);
            }
            return true;
        }

        private static bool Moved(Rect was, Rect now) =>
            Same(was.Width, now.Width) && Same(was.Height, now.Height)
            && !(Same(was.Left, now.Left) && Same(was.Top, now.Top));

        private static bool Same(double a, double b) => Math.Abs(a - b) <= Tolerance;

        private static Rect BoundsOf(Window w) => new Rect(w.Left, w.Top, w.ActualWidth, w.ActualHeight);
    }
}
