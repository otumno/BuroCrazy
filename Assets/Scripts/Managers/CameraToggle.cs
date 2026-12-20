// Файл: CameraToggle.cs

using System.Linq;
using UnityEngine;
using Utilities;

namespace Managers
{
    public class CameraToggle : MonoBehaviour
    {
        [Header("Камера и точки")]
        [SerializeField] private Camera _camera;
        [SerializeField] private Transform[] _positions;
        
        [Header("Настройки зума")]
        [Tooltip("Размер orthographicSize для стандартной камеры")]
        [SerializeField] private float _defaultOrthographicSize = 5.4f;

        [Header("Настройки перехода")]
        [SerializeField] private float _transitionSpeed = 5f;
        
        [Header("Управление")]
        [SerializeField] private string _scrollAxis = "Mouse ScrollWheel";
        [SerializeField] private KeyCode _keyCode = KeyCode.Tab;

        [Tooltip("Расстояние за одно деление колеса в мировых единицах")]
        [SerializeField, Min(.01f)] private float _scrollStep = 1f;

        private readonly ActiveRecord<bool> _shouldMuffle = new();
        private Vector3? _target;
        private Vector3 _velocity;
        private bool _scrolling;
        private PlayerInputController _input;

        private void Awake()
        {
            _input = FindFirstObjectByType<PlayerInputController>();
            _positions = _positions.OrderBy(t => t.position.y).ToArray();
            if (_positions.Length > 0)
                _camera.transform.position = _positions[0].position;
            _shouldMuffle.Subscribe(OnShouldMuffleChange);
            MusicPlayer.Instance.SetMuffled(false);
        }

        private void Update()
        {
            if (_camera == null || _positions.Length < 2) return;

            if (_input != null && _input.IsCutscenePlaying)
            {
                ClearMotion();
                return;
            }

            if (Input.GetKeyDown(_keyCode)) TogglePosition();

            float scroll = Input.GetAxisRaw(_scrollAxis);
            if (scroll != 0f && !PlayerInputController.IsPointerOverUI(Input.mousePosition))
                Scroll(scroll);

            if (_target.HasValue)
            {
                var current = _camera.transform.position;
                var next = Vector3.SmoothDamp(current, _target.Value, ref _velocity,
                    .09f, _transitionSpeed, Time.unscaledDeltaTime);
                if ((next - _target.Value).sqrMagnitude < .00001f)
                    SnapTo(_target.Value);
                else
                    _camera.transform.position = next;
            }

            _shouldMuffle.Value = GetShouldMuffle();
        }

        private void Scroll(float delta)
        {
            // Накапливаем быстрые деления. При смене направления или после Tab начинаем с видимой позиции.
            float y = _camera.transform.position.y;
            if (_scrolling && _target.HasValue && (_target.Value.y - y) * delta > 0f)
                y = _target.Value.y;
            else
                _velocity = Vector3.zero;

            // У Mouse ScrollWheel в InputManager чувствительность 0.1 на одно деление.
            float targetY = y + delta * 10f * _scrollStep;
            var bottom = _positions[0].position;
            var top = _positions[_positions.Length - 1].position;
            _target = Vector3.Lerp(bottom, top, Mathf.InverseLerp(bottom.y, top.y, targetY));
            _scrolling = true;
        }

        private void SnapTo(Vector3 point)
        {
            _camera.transform.position = point;
            ClearMotion();
        }

        private void OnDisable() => ClearMotion();

        private void ClearMotion()
        {
            _velocity = Vector3.zero;
            _target = null;
            _scrolling = false;
        }

        public void ResetToDefault()
        {
            if (_positions.Length > 0)
            {
                SnapTo(_positions[0].position);
            }
            // Сбрасываем orthographicSize на стандартное значение
            if (_camera != null && _defaultOrthographicSize > 0)
            {
                _camera.orthographicSize = _defaultOrthographicSize;
            }
            Debug.Log($"[CameraToggle] Reset to default position, orthographicSize={_defaultOrthographicSize}");
        }
        
        /// <summary>
        /// Явно устанавливает первую позицию камеры (используется после завершения туториала
        /// чтобы камера показывала на первую позицию, а не на последнюю)
        /// </summary>
        public void SetToFirstPosition()
        {
            if (_positions.Length > 0)
            {
                SnapTo(_positions[0].position);
                _camera.orthographicSize = _defaultOrthographicSize > 0 ? _defaultOrthographicSize : _camera.orthographicSize;
                Debug.Log($"[CameraToggle] SetToFirstPosition: позиция={_positions[0].position}, зум={_defaultOrthographicSize}");
            }
        }

        /// <summary>
        /// Явно устанавливает вторую позицию камеры (используется после клика на стол директора
        /// чтобы камера показывала на вторую позицию, а не на первую)
        /// </summary>
        public void SetToSecondPosition()
        {
            if (_positions.Length > 1)
            {
                SnapTo(_positions[1].position);
                _camera.orthographicSize = _defaultOrthographicSize > 0 ? _defaultOrthographicSize : _camera.orthographicSize;
                Debug.Log($"[CameraToggle] SetToSecondPosition: позиция={_positions[1].position}, зум={_defaultOrthographicSize}");
            }
            else if (_positions.Length > 0)
            {
                // Если есть только одна позиция, используем её
                SnapTo(_positions[0].position);
                _camera.orthographicSize = _defaultOrthographicSize > 0 ? _defaultOrthographicSize : _camera.orthographicSize;
                Debug.Log($"[CameraToggle] SetToSecondPosition: доступна только первая позиция={_positions[0].position}");
            }
        }

        // ChangeCameraButton в GameScene вызывает этот метод через UnityEvent.
        public void TogglePosition()
        {
            if (!isActiveAndEnabled || _positions.Length < 2 || (_input != null && _input.IsCutscenePlaying)) return;
            
            var currentPos = _camera.transform.position;
            var currentY = currentPos.y;
            
            // Находим текущую позицию относительно точек
            int currentIndex = 0;
            float minDist = float.MaxValue;
            for (int i = 0; i < _positions.Length; i++)
            {
                var dist = Mathf.Abs(_positions[i].position.y - currentY);
                if (dist < minDist)
                {
                    minDist = dist;
                    currentIndex = i;
                }
            }
            
            int next = currentIndex + 1;
            if (next >= _positions.Length) next = 0;
            _target = _positions[next].position;
            _scrolling = false;
            _velocity = Vector3.zero;
        }

        private bool GetShouldMuffle()
        {
            if (_positions.Length < 2) return false;
            var cameraPosition = _camera.transform.position; 
            var distanceToFirst = Vector3.SqrMagnitude(cameraPosition - _positions[0].position);
            var distanceToSecond = Vector3.SqrMagnitude(cameraPosition - _positions[1].position);
            return distanceToFirst > distanceToSecond;
        }

        private static void OnShouldMuffleChange(bool shouldMuffle, bool _) =>
            MusicPlayer.Instance.SetMuffled(shouldMuffle);
        
        private void OnDestroy()
        {
            _shouldMuffle.Dispose();
        }
    }
}
