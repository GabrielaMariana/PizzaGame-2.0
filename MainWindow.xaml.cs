using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Kinect;
using Microsoft.Kinect.Toolkit;
using Microsoft.Kinect.Toolkit.Controls;

namespace Microsoft.Samples.Kinect.ControlsBasics
{
    public partial class MainWindow : Window, INotifyPropertyChanged
    {
        private enum GameState { Menu, Playing, EndGame }
        private GameState currentState;

        public event PropertyChangedEventHandler PropertyChanged;
        private ImageSource videoSource;
        public ImageSource VideoSource
        {
            get { return this.videoSource; }
            set
            {
                if (this.videoSource != value)
                {
                    this.videoSource = value;
                    this.OnPropertyChanged("VideoSource");
                }
            }
        }

        private const int MaxGameTimeSeconds = 180;
        // NUEVA CONSTANTE: Bonificación de tiempo
        private const int TimeBonusSeconds = 30;

        private DispatcherTimer gameTimer;
        private int remainingGameTime;
        private int currentScore;
        private List<string> currentOrder;
        private Dictionary<string, int> ingredientsOnPizza;
        private Dictionary<string, bool> completedIngredients;

        private readonly KinectSensorChooser sensorChooser;
        private WriteableBitmap colorBitmap;
        private byte[] colorPixels;

        // Variables para el seguimiento de esqueletos y arrastre
        private Skeleton[] allSkeletons;
        private Image currentDraggingVisual;
        private string currentDraggingIngredient = null;
        private DispatcherTimer dragTimer;

        private static readonly Random random = new Random();
        private readonly List<string> allIngredients = new List<string> { "pepperoni", "tocino", "pimiento", "salchicha", "queso", "champiñones", "cebolla" };

        public MainWindow()
        {
            try
            {
                InitializeComponent();
                this.DataContext = this;

                this.sensorChooser = new KinectSensorChooser();
                this.sensorChooser.KinectChanged += SensorChooserOnKinectChanged;
                this.sensorChooserUi.KinectSensorChooser = this.sensorChooser;
                this.sensorChooser.Start();

                var regionSensorBinding = new Binding("Kinect") { Source = this.sensorChooser };
                BindingOperations.SetBinding(this.kinectRegion, KinectRegion.KinectSensorProperty, regionSensorBinding);

                this.gameTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                this.gameTimer.Tick += GameTimer_Tick;

                this.dragTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                this.dragTimer.Tick += DragTimer_Tick;

                SetGameState(GameState.Menu);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al inicializar: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        protected void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private void SensorChooserOnKinectChanged(object sender, KinectChangedEventArgs args)
        {
            if (args.OldSensor != null)
            {
                try
                {
                    args.OldSensor.ColorFrameReady -= SensorColorFrameReady;
                    args.OldSensor.SkeletonFrameReady -= SensorSkeletonFrameReady;
                    args.OldSensor.DepthStream.Disable();
                    args.OldSensor.SkeletonStream.Disable();
                    args.OldSensor.ColorStream.Disable();
                }
                catch (InvalidOperationException) { }
            }

            if (args.NewSensor != null)
            {
                try
                {
                    args.NewSensor.DepthStream.Enable(DepthImageFormat.Resolution640x480Fps30);
                    args.NewSensor.SkeletonStream.Enable(); // Habilitado
                    args.NewSensor.ColorStream.Enable(ColorImageFormat.RgbResolution640x480Fps30);

                    this.colorPixels = new byte[args.NewSensor.ColorStream.FramePixelDataLength];
                    this.colorBitmap = new WriteableBitmap(
                        args.NewSensor.ColorStream.FrameWidth,
                        args.NewSensor.ColorStream.FrameHeight,
                        96.0, 96.0, PixelFormats.Bgr32, null);
                    this.VideoSource = this.colorBitmap;

                    args.NewSensor.ColorFrameReady += SensorColorFrameReady;
                    args.NewSensor.SkeletonFrameReady += SensorSkeletonFrameReady; // Suscrito
                }
                catch (InvalidOperationException) { }
            }
        }

        private void SensorColorFrameReady(object sender, ColorImageFrameReadyEventArgs e)
        {
            using (ColorImageFrame colorFrame = e.OpenColorImageFrame())
            {
                if (colorFrame != null && this.colorBitmap != null)
                {
                    colorFrame.CopyPixelDataTo(this.colorPixels);
                    this.colorBitmap.WritePixels(
                        new Int32Rect(0, 0, this.colorBitmap.PixelWidth, this.colorBitmap.PixelHeight),
                        this.colorPixels,
                        this.colorBitmap.PixelWidth * sizeof(int),
                        0);
                }
            }
        }

        // Lógica para seguimiento de esqueleto y movimiento del ingrediente
        private void SensorSkeletonFrameReady(object sender, SkeletonFrameReadyEventArgs e)
        {
            using (SkeletonFrame skeletonFrame = e.OpenSkeletonFrame())
            {
                if (skeletonFrame == null) return;

                if (this.allSkeletons == null || this.allSkeletons.Length != skeletonFrame.SkeletonArrayLength)
                {
                    this.allSkeletons = new Skeleton[skeletonFrame.SkeletonArrayLength];
                }

                skeletonFrame.CopySkeletonDataTo(this.allSkeletons);

                Skeleton playerSkeleton = this.allSkeletons.FirstOrDefault(s => s.TrackingState == SkeletonTrackingState.Tracked);

                if (playerSkeleton != null && currentState == GameState.Playing)
                {
                    // Usamos la mano derecha para el arrastre
                    Joint rightHand = playerSkeleton.Joints[JointType.HandRight];

                    if (rightHand.TrackingState == JointTrackingState.Tracked)
                    {
                        Point handPosition = GetPointFromJoint(rightHand);

                        // Si hay un visual arrastrándose, actualizar su posición
                        if (currentDraggingVisual != null)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                Canvas.SetLeft(currentDraggingVisual, handPosition.X - currentDraggingVisual.Width / 2);
                                Canvas.SetTop(currentDraggingVisual, handPosition.Y - currentDraggingVisual.Height / 2);
                            });
                        }
                    }
                }
                else
                {
                    // Si el esqueleto se pierde o no está siendo rastreado, detener el arrastre.
                    StopKinectDrag();
                }
            }
        }

        // Convierte la posición de la articulación del esqueleto a la coordenada 2D del Canvas
        private Point GetPointFromJoint(Joint joint)
        {
            if (sensorChooser.Kinect == null) return new Point(0, 0);

            // Mapear la posición 3D al espacio de color 2D
            var point = sensorChooser.Kinect.CoordinateMapper.MapSkeletonPointToColorPoint(
                joint.Position,
                sensorChooser.Kinect.ColorStream.Format);

            // Escalar la posición proyectada para que se ajuste al tamaño del pizzaCanvas
            double scaleX = pizzaCanvas.ActualWidth / sensorChooser.Kinect.ColorStream.FrameWidth;
            double scaleY = pizzaCanvas.ActualHeight / sensorChooser.Kinect.ColorStream.FrameHeight;

            return new Point(point.X * scaleX, point.Y * scaleY);
        }

        private void WindowClosing(object sender, CancelEventArgs e)
        {
            this.sensorChooser?.Stop();
            this.gameTimer?.Stop();
            this.dragTimer?.Stop();
        }

        private void SetGameState(GameState newState)
        {
            currentState = newState;

            menuGrid.Visibility = Visibility.Collapsed;
            gameGrid.Visibility = Visibility.Collapsed;
            endGameGrid.Visibility = Visibility.Collapsed;

            switch (currentState)
            {
                case GameState.Menu:
                    menuGrid.Visibility = Visibility.Visible;
                    UpdateBestScoreDisplay(GetBestScore());
                    break;
                case GameState.Playing:
                    gameGrid.Visibility = Visibility.Visible;
                    StartGame();
                    break;
                case GameState.EndGame:
                    endGameGrid.Visibility = Visibility.Visible;
                    DisplayFinalScore();
                    break;
            }
        }

        #region Game Logic
        private void StartGame()
        {
            try
            {
                currentScore = 0;
                remainingGameTime = MaxGameTimeSeconds;
                ingredientsOnPizza = new Dictionary<string, int>();
                completedIngredients = new Dictionary<string, bool>();
                GenerateNewOrder();
                UpdateScoreDisplay();
                UpdateTimerDisplay();

                ClearPizzaToppings();
                gameTimer.Start();
                StopKinectDrag(); // Asegurar que no hay arrastre activo
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al iniciar juego: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void EndGame()
        {
            gameTimer.Stop();
            StopKinectDrag();
            SaveBestScore(currentScore);
            SetGameState(GameState.EndGame);
        }

        private void GameTimer_Tick(object sender, EventArgs e)
        {
            remainingGameTime--;
            UpdateTimerDisplay();
            if (remainingGameTime <= 0)
            {
                EndGame();
            }
        }

        private void GenerateNewOrder()
        {
            int numIngredients = random.Next(3, 6);
            currentOrder = allIngredients.OrderBy(x => random.Next()).Take(numIngredients).ToList();

            completedIngredients.Clear();
            foreach (var ingredient in currentOrder.Distinct())
            {
                completedIngredients[ingredient] = false;
            }

            UpdateOrderDisplay();
        }

        private void CheckOrderCompletion()
        {
            if (currentOrder == null || ingredientsOnPizza == null)
                return;

            bool allComplete = completedIngredients.Values.All(x => x);

            if (allComplete)
            {
                currentScore += 100;
                UpdateScoreDisplay();

                // BONIFICACIÓN DE TIEMPO AÑADIDA AQUÍ
                remainingGameTime += TimeBonusSeconds;
                UpdateTimerDisplay();

                ClearPizzaToppings();
                GenerateNewOrder();
                ShowOrderCompleteEffect();
            }
        }

        private void ClearPizzaToppings()
        {
            ingredientsOnPizza?.Clear();

            Dispatcher.Invoke(() =>
            {
                // Eliminar todos los elementos excepto la imagen de la base de la pizza
                var toppingsToRemove = pizzaCanvas.Children.OfType<UIElement>().Where(
                    element => element is Image img && img != pizzaImage).ToList();

                foreach (var topping in toppingsToRemove)
                {
                    pizzaCanvas.Children.Remove(topping);
                }
            });
        }
        #endregion

        #region UI Updates
        private void UpdateScoreDisplay()
        {
            Dispatcher.Invoke(() => pointsTextBlock.Text = $"PUNTOS: {currentScore}");
        }

        private void UpdateTimerDisplay()
        {
            Dispatcher.Invoke(() => timerTextBlock.Text = TimeSpan.FromSeconds(remainingGameTime).ToString(@"mm\:ss"));
        }

        private void DisplayFinalScore()
        {
            Dispatcher.Invoke(() => finalScoreTextBlock.Text = $"PUNTUACIÓN FINAL: {currentScore}");
        }

        private void UpdateBestScoreDisplay(int score)
        {
            Dispatcher.Invoke(() => bestScoreTextBlock.Text = $"MEJOR PUNTUACIÓN: {score}");
        }

        private void UpdateOrderDisplay()
        {
            Dispatcher.Invoke(() =>
            {
                if (currentOrder == null) return;

                var groupedOrder = currentOrder.GroupBy(x => x)
                    .ToDictionary(g => g.Key, g => g.Count());

                string orderText = "PEDIDO:\n";

                foreach (var ingredient in groupedOrder)
                {
                    int requiredCount = ingredient.Value;
                    int currentCount = ingredientsOnPizza.ContainsKey(ingredient.Key) ?
                                       ingredientsOnPizza[ingredient.Key] : 0;

                    string ingredientName = CultureInfo.CurrentCulture.TextInfo.ToTitleCase(ingredient.Key);

                    orderText += $"{ingredientName}: {currentCount}/{requiredCount}\n";
                }

                orderTextBlock.Text = orderText;
            });
        }

        private void ShowOrderCompleteEffect()
        {
            Dispatcher.Invoke(() =>
            {
                var animation = new System.Windows.Media.Animation.ColorAnimation(
                    Colors.Green,
                    Colors.White,
                    new Duration(TimeSpan.FromSeconds(1)));

                var brush = new SolidColorBrush(Colors.Green);
                orderTextBlock.Foreground = brush;
                brush.BeginAnimation(SolidColorBrush.ColorProperty, animation);
            });
        }
        #endregion

        #region Score Management
        private int GetBestScore()
        {
            return Application.Current.Properties.Contains("BestScore") ?
                       (int)Application.Current.Properties["BestScore"] : 0;
        }

        private void SaveBestScore(int score)
        {
            if (score > GetBestScore())
            {
                Application.Current.Properties["BestScore"] = score;
            }
        }
        #endregion

        #region Kinect Drag System
        private void Ingredient_Click(object sender, RoutedEventArgs e)
        {
            if (currentState != GameState.Playing) return;

            StopKinectDrag();

            try
            {
                var ingredientButton = sender as KinectCircleButton;
                string ingredientName = ingredientButton?.Tag as string;

                if (!string.IsNullOrEmpty(ingredientName))
                {
                    currentDraggingIngredient = ingredientName;

                    currentDraggingVisual = CreateDraggingVisual(ingredientName);
                    pizzaCanvas.Children.Add(currentDraggingVisual);

                    dragTimer.Start();
                    ingredientButton.Opacity = 0.7;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al seleccionar ingrediente: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void DragTimer_Tick(object sender, EventArgs e)
        {
            if (currentDraggingIngredient == null || currentDraggingVisual == null) return;

            Point currentPosition = new Point(
                Canvas.GetLeft(currentDraggingVisual) + currentDraggingVisual.Width / 2,
                Canvas.GetTop(currentDraggingVisual) + currentDraggingVisual.Height / 2);

            if (IsOverPizza(currentPosition))
            {
                AddIngredientToPizza(currentDraggingIngredient, currentPosition);
                StopKinectDrag();
                UpdateOrderDisplay();
                CheckOrderCompletion();
            }
        }

        private void StopKinectDrag()
        {
            dragTimer.Stop();
            currentDraggingIngredient = null;

            if (currentDraggingVisual != null && pizzaCanvas.Children.Contains(currentDraggingVisual))
            {
                pizzaCanvas.Children.Remove(currentDraggingVisual);
            }
            currentDraggingVisual = null;

            Dispatcher.Invoke(() =>
            {
                if (wrapPanelIngredientes != null)
                {
                    foreach (var child in wrapPanelIngredientes.Children)
                    {
                        if (child is KinectCircleButton btn)
                        {
                            btn.Opacity = 1.0;
                        }
                    }
                }
            });
        }

        private Image CreateDraggingVisual(string ingredientName)
        {
            string imageUri = $"Images/Ingredientes/{ingredientName}.png";

            return new Image
            {
                Source = new BitmapImage(new Uri(imageUri, UriKind.Relative)),
                Width = 80,
                Height = 80,
                Opacity = 0.9,
                IsHitTestVisible = false
            };
        }

        private bool IsOverPizza(Point position)
        {
            double centerX = pizzaCanvas.ActualWidth / 2;
            double centerY = pizzaCanvas.ActualHeight / 2;
            double radius = pizzaCanvas.ActualWidth / 2;

            double distance = Math.Sqrt(Math.Pow(position.X - centerX, 2) + Math.Pow(position.Y - centerY, 2));

            return distance < radius - 30;
        }

        private void AddIngredientToPizza(string ingredientName, Point position)
        {
            try
            {
                if (ingredientsOnPizza.ContainsKey(ingredientName))
                {
                    ingredientsOnPizza[ingredientName]++;
                }
                else
                {
                    ingredientsOnPizza[ingredientName] = 1;
                }

                CheckIngredientCompletion(ingredientName);

                AddIngredientVisual(ingredientName, position);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error al agregar ingrediente: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CheckIngredientCompletion(string ingredientName)
        {
            if (currentOrder == null || !completedIngredients.ContainsKey(ingredientName)) return;

            int requiredCount = currentOrder.Count(x => x == ingredientName);
            int currentCount = ingredientsOnPizza.ContainsKey(ingredientName) ? ingredientsOnPizza[ingredientName] : 0;

            completedIngredients[ingredientName] = currentCount >= requiredCount;
        }

        private void AddIngredientVisual(string ingredientName, Point position)
        {
            try
            {
                string imageUri = $"Images/Ingredientes/{ingredientName}.png";

                Image topping = new Image
                {
                    Source = new BitmapImage(new Uri(imageUri, UriKind.Relative)),
                    Width = 60,
                    Height = 60,
                    IsHitTestVisible = false,
                    Opacity = 0.9
                };

                Dispatcher.Invoke(() =>
                {
                    pizzaCanvas.Children.Add(topping);

                    double offsetX = (random.NextDouble() - 0.5) * 80;
                    double offsetY = (random.NextDouble() - 0.5) * 80;

                    Canvas.SetLeft(topping, position.X + offsetX - topping.Width / 2);
                    Canvas.SetTop(topping, position.Y + offsetY - topping.Height / 2);
                });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Error visualizando ingrediente: {ex.Message}");
            }
        }
        #endregion

        #region Event Handlers
        private void PlayButtonClick(object sender, RoutedEventArgs e) => SetGameState(GameState.Playing);
        private void OptionsButtonClick(object sender, RoutedEventArgs e) => MessageBox.Show("Opciones no implementadas.");
        private void ExitButtonClick(object sender, RoutedEventArgs e) => Application.Current.Shutdown();
        private void ReattemptButtonClick(object sender, RoutedEventArgs e) => SetGameState(GameState.Playing);
        private void MenuButtonClick(object sender, RoutedEventArgs e) => SetGameState(GameState.Menu);
        #endregion
    }
}