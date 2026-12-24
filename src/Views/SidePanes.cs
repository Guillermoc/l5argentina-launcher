using System;

namespace L5ArgentinaLauncher.Views
{
    /// <summary>
    /// Qué paneles laterales se ven según el ancho de la ventana (ADR-074). La usan el Buscador y el
    /// editor de Mazos. Cada panel se cierra solo cuando no entra y vuelve cuando entra; el que cerró
    /// el usuario queda cerrado. Cuentas puras, sin controles.
    /// </summary>
    public sealed class SidePanes
    {
        /// <summary>Lo que no es panel: márgenes del cuerpo (16+16), los dos rieles (18+18) y el mínimo del centro.</summary>
        public const double Reserved = 32 + 36 + 300;

        private readonly double _leftDefault, _rightDefault;
        private bool _wantLeft = true, _wantRight = true;
        private bool _rightFirst;                       // el último que abrió el usuario gana el lugar
        private double _leftHeldAt, _rightHeldAt;       // cerrado hasta que la ventana pase este ancho; 0 = no
        private double _window;

        /// <summary>Ancho elegido con el mouse.</summary>
        public double LeftWidth { get; set; }
        public double RightWidth { get; set; }

        public bool LeftOn { get; private set; }
        public bool RightOn { get; private set; }

        /// <summary>¿Entra, aunque sea cerrando el otro? Si no, el riel se apaga.</summary>
        public bool LeftFits { get; private set; }
        public bool RightFits { get; private set; }

        /// <summary>Ancho a mostrar: el elegido, o menos si la ventana no da (nunca menos que el de fábrica).</summary>
        public double LeftShown { get; private set; }
        public double RightShown { get; private set; }

        public SidePanes(double left, double right)
        {
            LeftWidth = _leftDefault = left;
            RightWidth = _rightDefault = right;
        }

        /// <summary>El usuario abrió o cerró un panel.</summary>
        public void Toggle(bool right, bool on)
        {
            // Cerrar uno hace lugar, pero el otro no tiene por qué saltar: espera a que crezca la ventana
            if (!on) HoldClosed();
            if (right) { _wantRight = on; _rightHeldAt = 0; }
            else { _wantLeft = on; _leftHeldAt = 0; }
            if (on) _rightFirst = right;
            Update(_window);
        }

        /// <summary>Los que ahora están cerrados siguen así hasta que la ventana crezca.</summary>
        public void HoldClosed()
        {
            if (!LeftOn) _leftHeldAt = Math.Max(_leftHeldAt, _window);
            if (!RightOn) _rightHeldAt = Math.Max(_rightHeldAt, _window);
        }

        /// <summary>
        /// Lado a lado: arranca con los paneles cerrados (salvo los filtros, si se piden) y los suelta
        /// cuando la ventana crece.
        /// </summary>
        public void StartSideBySide(double window, bool keepLeft)
        {
            _leftHeldAt = keepLeft ? 0 : window;
            _rightHeldAt = window;
            if (keepLeft) { _wantLeft = true; _rightFirst = false; }
            Update(window);
        }

        public void Update(double window)
        {
            _window = window;
            if (window > _leftHeldAt + 1) _leftHeldAt = 0;
            if (window > _rightHeldAt + 1) _rightHeldAt = 0;

            var room = window - Reserved + 0.5;         // medio DIP por el redondeo de la escala
            var needLeft = Math.Min(LeftWidth, _leftDefault);
            var needRight = Math.Min(RightWidth, _rightDefault);
            LeftFits = needLeft <= room;
            RightFits = needRight <= room;

            LeftOn = _wantLeft && _leftHeldAt == 0 && LeftFits;
            RightOn = _wantRight && _rightHeldAt == 0 && RightFits;
            if (LeftOn && RightOn && needLeft + needRight > room)
            {
                if (_rightFirst) LeftOn = false;
                else RightOn = false;
            }

            LeftShown = LeftOn ? Math.Min(LeftWidth, room - (RightOn ? needRight : 0)) : 0;
            RightShown = RightOn ? Math.Min(RightWidth, room - LeftShown) : 0;
        }
    }
}
