using TMPro;
using UnityEngine;

//Current period (Dia / Noite), how long until it changes, the night's waves and the trap keys
public class RushUI : MonoBehaviour
{
    [SerializeField] private TextMeshProUGUI phaseText;
    [SerializeField] private TextMeshProUGUI phaseTimerText;
    [SerializeField] private GameObject calmGameObject; //shown by day
    [SerializeField] private GameObject rushGameObject; //shown at night

    private void Start()
    {
        GameManager.Instance.OnStateChanged += GameManager_OnStateChanged;
        Hide();
    }

    private void GameManager_OnStateChanged(object sender, System.EventArgs e)
    {
        if (GameManager.Instance.IsGamePlaying())
        {
            Show();
        }
        else
        {
            Hide();
        }
    }

    private void Update()
    {
        GameManager gameManager = GameManager.Instance;
        RatManager ratManager = RatManager.Instance;
        bool isNight = gameManager.IsNight();
        string timeLeft = FormatTime(gameManager.GetGamePlayingTimeRemaining());

        calmGameObject.SetActive(!isNight);
        rushGameObject.SetActive(isNight);

        if (isNight)
        {
            phaseText.text = $"NOITE {gameManager.GetDayNumber()}";
            phaseTimerText.text = $"amanhece em {timeLeft}";
            if (ratManager != null)
            {
                phaseTimerText.text += $"\nonda {ratManager.GetWave()}/{ratManager.GetWavesPerNight()} · {ratManager.GetRatCount()} ratos"
                    + $"\nmunição reserva: {RushEconomy.Instance.GetAmmoReserve()}";
            }
        }
        else
        {
            phaseText.text = $"DIA {gameManager.GetDayNumber()}";
            phaseTimerText.text = $"anoitece em {timeLeft}";
        }

        if (ratManager != null)
        {
            phaseTimerText.text += $"\n[1] Ratoeira ${ratManager.GetTrapCost(TrapType.Mousetrap)}  [2] Cola ${ratManager.GetTrapCost(TrapType.Glue)}";
        }
    }

    private static string FormatTime(float seconds)
    {
        int totalSeconds = Mathf.CeilToInt(seconds);
        return $"{totalSeconds / 60}:{totalSeconds % 60:00}";
    }

    private void Show()
    {
        gameObject.SetActive(true);
    }

    private void Hide()
    {
        gameObject.SetActive(false);
    }
}
