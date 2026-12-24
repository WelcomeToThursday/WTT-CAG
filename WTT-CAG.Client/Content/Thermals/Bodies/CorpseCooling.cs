using EFT;
using UnityEngine;
using WTT_CAG.Client.Content.Thermals.Simulation;

namespace WTT_CAG.Client.Content.Thermals.Bodies;

// Cools a dead player's skin towards the surroundings, so bodies slowly fade on thermal. The game
// otherwise leaves them at the last living temperature. Newton's law of cooling on skin surface
// temperature; skin cools far faster than the core does.
public class CorpseCooling : MonoBehaviour
{
    // Until a thermal device has worked the raid's air temperature out (ThermalWorld.Refresh only runs
    // while one is rendering).
    private const float FallbackAmbientCelsius = 15f;

    // Time for the gap to ambient to shrink by about two thirds.
    private const float TimeConstantSeconds = 3600f;

    private const float UpdateIntervalSeconds = 5f;

    private Player? _player;
    private float _celsius;
    private float _lastStep;
    private float _nextUpdate;

    private void Awake()
    {
        _player = GetComponent<Player>();
        _celsius = _player ? _player!.HealthController.Temperature.Current : 36.6f;
        _lastStep = Time.time;
        _nextUpdate = Time.time + UpdateIntervalSeconds;
    }

    private void Update()
    {
        if (Time.time < _nextUpdate) { return; }

        _nextUpdate = Time.time + UpdateIntervalSeconds;

        if (!_player || _player!.PlayerBody == null)
        {
            Destroy(this);
            return;
        }

        // Stepped rather than worked out from the time of death: the air changes through the raid.
        var ambient = ThermalWorld.Refreshed ? ThermalWorld.AirC : FallbackAmbientCelsius;
        var elapsed = Time.time - _lastStep;
        _lastStep = Time.time;
        _celsius = ambient + (_celsius - ambient) * Mathf.Exp(-elapsed / TimeConstantSeconds);

        _player.PlayerBody.SetTemperatureForBody(_celsius);
    }
}
