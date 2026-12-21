#!/usr/bin/env python3
"""ShootAR: Phantom Edition - procedural audio generator.

Every sound in Assets/Resources/Audio is synthesized from scratch with numpy
(no samples, no copyrighted recordings). The output is released under CC0-1.0
as part of the ShootAR project. Re-run from the repository root:

    python3 Tools/generate_audio.py
"""
import os
import wave
import numpy as np

SR = 44100
ROOT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                    "Assets", "Resources", "Audio")
RNG = np.random.default_rng(0x5A0A7A2)


def n_of(sec):
    return max(1, int(SR * sec))


def t_of(n):
    return np.arange(n, dtype=np.float64) / SR


def noise(n):
    return RNG.standard_normal(n)


def spectral_filter(x, low=None, high=None, smooth=0.25):
    """Zero-phase smooth band filter using FFT with gaussian edges."""
    n = len(x)
    spec = np.fft.rfft(x)
    freqs = np.fft.rfftfreq(n, 1.0 / SR)
    gain = np.ones_like(freqs)
    if high is not None:
        gain *= 1.0 / (1.0 + np.exp(-(np.log(freqs + 1e-6) - np.log(high)) / smooth))
    if low is not None:
        gain *= 1.0 / (1.0 + np.exp((np.log(freqs + 1e-6) - np.log(low)) / smooth))
    return np.fft.irfft(spec * gain, n)


def exp_env(n, tau, attack=0.002):
    t = t_of(n)
    env = np.exp(-t / max(tau, 1e-4))
    a = max(1, int(attack * SR))
    if a < n:
        env[:a] *= np.linspace(0.0, 1.0, a)
    return env


def sweep(n, f0, f1, curve=1.0):
    t = t_of(n)
    u = np.power(t / max(t[-1], 1e-6), curve)
    freq = f0 + (f1 - f0) * u
    phase = 2.0 * np.pi * np.cumsum(freq) / SR
    return np.sin(phase)


def mix_into(dst, src, offset=0.0, gain=1.0):
    i = int(offset * SR)
    j = min(len(dst), i + len(src))
    if j > i:
        dst[i:j] += src[:j - i] * gain


def normalize(x, peak=0.89):
    m = np.max(np.abs(x)) + 1e-9
    return x * (peak / m)


def save(name, x, subdir, peak=0.89, stereo=False):
    folder = os.path.join(ROOT, subdir)
    os.makedirs(folder, exist_ok=True)
    x = np.asarray(x, dtype=np.float64)
    x = normalize(x, peak)
    pcm = np.int16(np.clip(x, -1, 1) * 32767)
    path = os.path.join(folder, name + ".wav")
    if stereo:
        if pcm.ndim == 1:
            pcm = np.stack([pcm, pcm], axis=1)
        data = pcm.astype("<i2").tobytes()
    else:
        data = pcm.astype("<i2").tobytes()
    with wave.open(path, "wb") as w:
        w.setnchannels(2 if stereo else 1)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(data)
    return path


# ---------------------------------------------------------------------------
# Gunshot synthesis
# ---------------------------------------------------------------------------

def gunshot(profile, seed_shift=0):
    """profile keys: dur, f0, f1, body_tau, crack_cut_hi, crack_cut_lo,
    crack_tau, crack_gain, body_gain, tail_gain, tail_tau, metal, metal_f,
    energy (bool), suppressed (bool), echo"""
    global RNG
    RNG = np.random.default_rng(0xC0FFEE + seed_shift)
    dur = profile.get("dur", 0.35)
    n = n_of(dur)
    out = np.zeros(n)

    # 1. Low-frequency pressure wave / body
    nb = n_of(min(dur, profile.get("body_tau", 0.12) * 5))
    body = sweep(nb, profile["f0"], profile["f1"], curve=0.55) * exp_env(nb, profile.get("body_tau", 0.10), 0.0008)
    body += 0.4 * sweep(nb, profile["f0"] * 2.02, profile["f1"] * 1.6, curve=0.8) * exp_env(nb, profile.get("body_tau", 0.1) * 0.6)
    mix_into(out, body, 0.0, profile.get("body_gain", 0.9))

    # 2. Broadband muzzle crack
    nc = n_of(min(dur, profile.get("crack_tau", 0.05) * 6))
    raw = noise(nc)
    crack = spectral_filter(raw, profile.get("crack_lo", 900), profile.get("crack_hi", 6500), 0.18)
    crack *= exp_env(nc, profile.get("crack_tau", 0.045), 0.0004)
    mix_into(out, crack, 0.0, profile.get("crack_gain", 0.9))

    # 3. Mid band "bark"
    nm = n_of(min(dur, 0.11))
    mid = spectral_filter(noise(nm), 280, 1700, 0.3) * exp_env(nm, profile.get("mid_tau", 0.035), 0.001)
    mix_into(out, mid, 0.0, profile.get("mid_gain", 0.6))

    # 4. Room / outdoor tail
    if profile.get("tail_gain", 0.25) > 0:
        nt = n_of(min(dur, profile.get("tail_tau", 0.28) * 4))
        tail = spectral_filter(noise(nt), 120, 1400, 0.35) * exp_env(nt, profile.get("tail_tau", 0.22), 0.01)
        mix_into(out, tail, 0.012, profile.get("tail_gain", 0.25))

    # 5. Mechanical click (bolt / slide) for kinetic guns
    if profile.get("metal", 0.18) > 0:
        nm2 = n_of(0.045)
        mf = profile.get("metal_f", 2600)
        metal = (np.sin(2 * np.pi * mf * t_of(nm2)) +
                 0.6 * np.sin(2 * np.pi * mf * 1.51 * t_of(nm2))) * exp_env(nm2, 0.012, 0.0005)
        mix_into(out, metal, profile.get("metal_delay", 0.028), profile.get("metal", 0.18))

    # 6. Suppressed variant: hiss + thump, high frequencies rolled off
    if profile.get("suppressed"):
        out = spectral_filter(out, None, 3200, 0.2) * 0.85
        nh = n_of(0.12)
        hiss = spectral_filter(noise(nh), 1800, 6500, 0.25) * exp_env(nh, 0.04, 0.004)
        mix_into(out, hiss, 0.0, 0.35)

    # 7. Energy weapons: descending zap + ring modulation
    if profile.get("energy"):
        nz = n_of(0.30)
        tt = t_of(nz)
        zap = np.sin(2 * np.pi * np.cumsum(3200 * np.exp(-tt * 14) + 180) / SR)
        zap += 0.5 * np.sin(2 * np.pi * 90 * tt + 3 * np.sin(2 * np.pi * 430 * tt))
        zap *= exp_env(nz, 0.09, 0.003)
        mix_into(out, zap, 0.0, 0.65)
        fizz = spectral_filter(noise(n_of(0.18)), 2400, 9000, 0.3) * exp_env(n_of(0.18), 0.055, 0.002)
        mix_into(out, fizz, 0.0, 0.3)

    # 8. Subtle compression / saturation
    out = np.tanh(out * 1.6) / 1.2
    return out


WEAPON_SOUNDS = {
    # id: (base profile, variants, pitch_jitter)
    "standard_pistol": (dict(dur=0.34, f0=210, f1=80, body_tau=0.075, crack_tau=0.038, crack_lo=900, crack_hi=6200,
                             metal=0.14, metal_f=2900, tail_tau=0.18, tail_gain=0.2), 3),
    "heavy_pistol": (dict(dur=0.52, f0=150, f1=48, body_tau=0.15, crack_tau=0.06, crack_lo=600, crack_hi=4800,
                          metal=0.2, metal_f=1900, tail_tau=0.30, tail_gain=0.3), 3),
    "suppressed_pistol": (dict(dur=0.30, f0=170, f1=85, body_tau=0.055, crack_tau=0.02, crack_gain=0.35,
                               crack_lo=500, crack_hi=3000, mid_gain=0.35, metal=0.1, metal_f=3100,
                               tail_gain=0.08, tail_tau=0.1, suppressed=True), 2),
    "burst_pistol": (dict(dur=0.30, f0=230, f1=95, body_tau=0.06, crack_tau=0.03, crack_lo=1100, crack_hi=7000,
                          metal=0.18, metal_f=3300, tail_gain=0.15), 3),
    "revolver": (dict(dur=0.64, f0=165, f1=40, body_tau=0.18, crack_tau=0.075, crack_lo=500, crack_hi=5200,
                      metal=0.22, metal_f=1500, tail_tau=0.38, tail_gain=0.32), 2),
    "compact_smg": (dict(dur=0.24, f0=255, f1=105, body_tau=0.05, crack_tau=0.028, crack_lo=1200, crack_hi=7200,
                         metal=0.15, metal_f=3600, tail_tau=0.12, tail_gain=0.14), 3),
    "rapid_smg": (dict(dur=0.20, f0=300, f1=130, body_tau=0.04, crack_tau=0.022, crack_lo=1400, crack_hi=8000,
                       metal=0.13, metal_f=4100, tail_tau=0.1, tail_gain=0.1), 3),
    "tactical_smg": (dict(dur=0.26, f0=235, f1=92, body_tau=0.06, crack_tau=0.03, crack_lo=1000, crack_hi=6800,
                          metal=0.17, metal_f=3100, tail_tau=0.16, tail_gain=0.16), 3),
    "assault_rifle": (dict(dur=0.38, f0=180, f1=62, body_tau=0.095, crack_tau=0.045, crack_lo=800, crack_hi=6600,
                           metal=0.19, metal_f=2500, tail_tau=0.24, tail_gain=0.24), 3),
    "burst_assault_rifle": (dict(dur=0.36, f0=195, f1=70, body_tau=0.085, crack_tau=0.04, crack_lo=900, crack_hi=6800,
                                 metal=0.19, metal_f=2700, tail_tau=0.22, tail_gain=0.22), 3),
    "carbine_rifle": (dict(dur=0.34, f0=205, f1=78, body_tau=0.08, crack_tau=0.036, crack_lo=1000, crack_hi=7000,
                           metal=0.18, metal_f=2800, tail_tau=0.2, tail_gain=0.2), 3),
    "bullpup_rifle": (dict(dur=0.36, f0=172, f1=66, body_tau=0.085, crack_tau=0.04, crack_lo=850, crack_hi=6400,
                           metal=0.21, metal_f=2300, tail_tau=0.22, tail_gain=0.22), 2),
    "battle_rifle": (dict(dur=0.50, f0=140, f1=48, body_tau=0.14, crack_tau=0.06, crack_lo=650, crack_hi=5400,
                          metal=0.2, metal_f=2000, tail_tau=0.32, tail_gain=0.3), 2),
    "dmr": (dict(dur=0.58, f0=132, f1=44, body_tau=0.16, crack_tau=0.065, crack_lo=700, crack_hi=5800,
                 metal=0.18, metal_f=2200, tail_tau=0.36, tail_gain=0.3), 2),
    "bolt_sniper": (dict(dur=0.95, f0=118, f1=34, body_tau=0.23, crack_tau=0.095, crack_lo=520, crack_hi=6000,
                         metal=0.22, metal_f=1700, tail_tau=0.62, tail_gain=0.4), 2),
    "semi_sniper": (dict(dur=0.80, f0=130, f1=40, body_tau=0.19, crack_tau=0.08, crack_lo=650, crack_hi=6200,
                         metal=0.2, metal_f=2100, tail_tau=0.5, tail_gain=0.34), 2),
    "pump_shotgun": (dict(dur=0.72, f0=110, f1=38, body_tau=0.2, crack_tau=0.09, crack_lo=420, crack_hi=4200,
                          mid_gain=0.85, metal=0.2, metal_f=1250, metal_delay=0.08, tail_tau=0.42, tail_gain=0.35), 2),
    "auto_shotgun": (dict(dur=0.58, f0=118, f1=42, body_tau=0.17, crack_tau=0.075, crack_lo=450, crack_hi=4600,
                          mid_gain=0.8, metal=0.2, metal_f=1350, metal_delay=0.05, tail_tau=0.34, tail_gain=0.3), 2),
    "double_barrel": (dict(dur=0.86, f0=102, f1=32, body_tau=0.25, crack_tau=0.1, crack_lo=380, crack_hi=4000,
                           mid_gain=0.9, metal=0.16, metal_f=1100, metal_delay=0.09, tail_tau=0.52, tail_gain=0.4), 2),
    "light_machine_gun": (dict(dur=0.44, f0=150, f1=52, body_tau=0.12, crack_tau=0.05, crack_lo=700, crack_hi=5200,
                 metal=0.22, metal_f=2000, tail_tau=0.3, tail_gain=0.28), 3),
    "energy_blaster": (dict(dur=0.42, f0=120, f1=50, body_tau=0.07, crack_tau=0.025, crack_lo=1500, crack_hi=8000,
                            crack_gain=0.4, mid_gain=0.3, metal=0.0, tail_gain=0.16, tail_tau=0.2, energy=True), 3),
}


def make_weapon_sounds():
    for wid, (profile, variants) in WEAPON_SOUNDS.items():
        for i in range(1, variants + 1):
            pr = dict(profile)
            # small per-variant variation so bursts do not sound machine-stamped
            var = 1.0 + (i - 2) * 0.035
            pr["f0"] = profile["f0"] * var
            pr["f1"] = profile["f1"] * var
            if i > 1:
                pr["body_tau"] = profile.get("body_tau", 0.1) * (1.0 + 0.08 * (i - 2))
            x = gunshot(pr, seed_shift=hash(wid) % 10000 + i * 97)
            save("%s_%d" % (wid, i), x, "Weapons", peak=0.92)


# ---------------------------------------------------------------------------
# Auxiliary / SFX synthesis
# ---------------------------------------------------------------------------

def click(freq=1400, dur=0.06, tau=0.012, noise_gain=0.25, tone_gain=0.8):
    n = n_of(dur)
    t = t_of(n)
    x = tone_gain * np.sin(2 * np.pi * freq * t) * exp_env(n, tau, 0.0005)
    x += 0.4 * tone_gain * np.sin(2 * np.pi * freq * 2.3 * t) * exp_env(n, tau * 0.5, 0.0005)
    x += noise_gain * spectral_filter(noise(n), freq * 0.7, freq * 3.2, 0.2) * exp_env(n, tau * 0.6, 0.0003)
    return x


def sweep_tone(f0, f1, dur, tau, wave_mix=0.0, attack=0.004, curve=1.0):
    n = n_of(dur)
    s = sweep(n, f0, f1, curve)
    if wave_mix > 0:
        s = (1 - wave_mix) * s + wave_mix * np.sign(s)
    return s * exp_env(n, tau, attack)


def noise_burst(lo, hi, dur, tau, smooth=0.25, attack=0.002):
    n = n_of(dur)
    return spectral_filter(noise(n), lo, hi, smooth) * exp_env(n, tau, attack)


def make_aux():
    A = {}
    # Reload sequence
    A["reload_mag_out"] = np.concatenate([click(900, 0.07, 0.014, 0.4, 0.5),
                                          noise_burst(500, 2600, 0.18, 0.05, 0.3) * 0.5])
    n = n_of(0.08)
    mag_in = click(620, 0.08, 0.018, 0.45, 0.8)
    A["reload_mag_in"] = np.concatenate([mag_in, click(1500, 0.07, 0.012, 0.3, 0.6) * 0.7, click(1100, 0.05, 0.01, 0.2, 0.5) * 0.5])
    # bolt pull: rising metallic scrape + click
    n = n_of(0.26)
    scrape = spectral_filter(noise(n), 1600, 5200, 0.25) * np.linspace(0.1, 1, n) ** 2 * 0.55
    A["bolt_pull"] = np.concatenate([scrape, click(1800, 0.08, 0.015, 0.4, 0.8), click(1000, 0.06, 0.012, 0.3, 0.6) * 0.6])
    # shell insert (shotgun)
    n = n_of(0.14)
    A["reload_shell"] = np.concatenate([spectral_filter(noise(n), 400, 2200, 0.3) * exp_env(n, 0.04, 0.01) * 0.4,
                                        click(700, 0.08, 0.016, 0.45, 0.8)])
    A["empty_click"] = click(1750, 0.07, 0.009, 0.35, 0.9)
    # weapon switch: cloth rustle + click
    n = n_of(0.22)
    A["weapon_switch"] = np.concatenate([spectral_filter(noise(n), 250, 2400, 0.3) * exp_env(n, 0.07, 0.02) * 0.5,
                                         click(1200, 0.07, 0.014, 0.35, 0.7)])
    # ammo pickup: bright rising arpeggio
    def seq(freqs, step, dur, tau, wave_mix=0.3):
        out = np.zeros(n_of(step * len(freqs) + dur))
        for i, f in enumerate(freqs):
            mix_into(out, sweep_tone(f, f, dur, tau, wave_mix), i * step, 0.8)
        return out
    A["ammo_pickup"] = seq([660, 880, 1320], 0.06, 0.14, 0.07)
    A["shell_drop"] = np.concatenate([np.concatenate([click(4200, 0.05, 0.01, 0.25, 0.8) * 0.5,
                                                      np.zeros(n_of(0.04)),
                                                      click(3600, 0.06, 0.015, 0.2, 0.6) * 0.35,
                                                      np.zeros(n_of(0.07)),
                                                      click(3100, 0.05, 0.018, 0.15, 0.4) * 0.22])])
    A["impact_metal"] = np.concatenate([noise_burst(2200, 9000, 0.16, 0.025, 0.2) * 0.8,
                                        sweep_tone(2300, 2100, 0.3, 0.08, 0.2) * 0.5,
                                        sweep_tone(3480, 3300, 0.25, 0.05, 0.2) * 0.35])
    A["impact_wall"] = np.concatenate([noise_burst(300, 3200, 0.14, 0.03, 0.3) * 0.9,
                                       sweep_tone(160, 70, 0.16, 0.05, 0.0) * 0.6])
    n = n_of(0.28)
    flyby = spectral_filter(noise(n), 700, 3800, 0.3) * np.sin(np.linspace(0, np.pi, n)) ** 2
    flyby *= (0.4 + 0.6 * np.sin(np.linspace(0, 2 * np.pi, n) * 1.0 + 0.5) ** 2)
    A["bullet_flyby"] = flyby
    A["hit_target"] = np.concatenate([sweep_tone(320, 130, 0.12, 0.035, 0.3) * 0.9,
                                      noise_burst(500, 3200, 0.08, 0.02, 0.3) * 0.6])
    A["hit_armor"] = np.concatenate([click(2500, 0.12, 0.03, 0.5, 0.7),
                                     sweep_tone(900, 600, 0.14, 0.04, 0.2) * 0.5])
    # Player hurt / down
    hurt = np.concatenate([sweep_tone(220, 90, 0.28, 0.09, 0.35, curve=0.6),
                           noise_burst(200, 1600, 0.14, 0.03, 0.3) * 0.5])
    A["player_hurt"] = hurt
    down = np.concatenate([sweep_tone(180, 45, 0.7, 0.28, 0.3, 0.01, 0.8),
                           sweep_tone(90, 30, 0.9, 0.35, 0.4) * 0.7,
                           noise_burst(100, 900, 0.7, 0.2, 0.35) * 0.3])
    A["player_down"] = down
    # Victory / defeat stings
    def chord(freqs, dur, tau, wave_mix=0.25, arp=0.0):
        n = n_of(dur)
        out = np.zeros(n)
        for i, f in enumerate(freqs):
            off = i * arp
            x = sweep_tone(f, f * 1.003, dur - off, tau, wave_mix, 0.01)
            mix_into(out, x, off, 0.55 / max(1, len(freqs) ** 0.5))
        return out
    A["victory"] = np.concatenate([chord([261.6, 329.6, 392.0], 0.55, 0.3, 0.2), chord([392.0, 523.3, 659.3], 1.3, 0.55, 0.2)])
    A["defeat"] = np.concatenate([chord([220.0, 261.6, 311.1], 0.6, 0.35, 0.3), chord([146.8, 174.6, 207.7], 1.4, 0.6, 0.35)])
    # Multiplayer notifications / connect / disconnect
    A["mp_notify"] = seq([880, 1174.7], 0.08, 0.16, 0.08, 0.2)
    A["mp_connect"] = seq([523.3, 659.3, 784.0, 1046.5], 0.075, 0.2, 0.1, 0.2)
    A["mp_disconnect"] = seq([784.0, 587.3, 392.0, 261.6], 0.09, 0.24, 0.12, 0.25)
    A["match_start"] = seq([392.0, 523.3, 659.3, 880.0], 0.11, 0.32, 0.14, 0.2)
    A["countdown"] = click(880, 0.12, 0.025, 0.1, 0.9)
    A["respawn"] = np.concatenate([sweep_tone(300, 900, 0.4, 0.16, 0.15, 0.01, 0.6),
                                   noise_burst(1500, 6000, 0.3, 0.08, 0.3) * 0.25])
    A["hitmarker"] = click(2400, 0.05, 0.008, 0.2, 1.0)
    A["kill_confirm"] = np.concatenate([seq([1320, 1760, 2640], 0.055, 0.16, 0.07, 0.15)])
    # UI
    A["ui_click"] = click(1250, 0.055, 0.01, 0.18, 0.8)
    A["ui_press"] = click(760, 0.06, 0.012, 0.2, 0.8)
    A["ui_back"] = sweep_tone(900, 520, 0.1, 0.03, 0.2)
    A["ui_toggle"] = np.concatenate([click(1600, 0.045, 0.008, 0.1, 0.8), np.zeros(n_of(0.03)), click(2100, 0.05, 0.009, 0.1, 0.7)])
    A["ui_error"] = np.concatenate([sweep_tone(190, 150, 0.18, 0.09, 0.4), np.zeros(n_of(0.04)), sweep_tone(170, 130, 0.22, 0.1, 0.4)])
    A["ui_open"] = np.concatenate([sweep_tone(420, 900, 0.14, 0.06, 0.15)])
    for name, x in A.items():
        save(name, x, "Aux", peak=0.86)


def make_music():
    """Dark, minimal ambient loops (stereo, seamless enough via fades)."""
    def pad_loop(dur, freqs, pulse_bpm, seed, name, brightness=0.35):
        global RNG
        RNG = np.random.default_rng(seed)
        n = n_of(dur)
        t = t_of(n)
        left = np.zeros(n)
        right = np.zeros(n)
        for k, f in enumerate(freqs):
            det = 1.0 + 0.003 * (k - 1)
            lfo = 0.55 + 0.45 * np.sin(2 * np.pi * (0.07 + 0.013 * k) * t + k)
            s1 = np.sin(2 * np.pi * f * det * t + 0.4 * np.sin(2 * np.pi * (0.11 + 0.02 * k) * t))
            s2 = np.sin(2 * np.pi * f * 1.005 * t + 0.3 * np.sin(2 * np.pi * 0.09 * t))
            left += s1 * lfo * (0.45 / len(freqs))
            right += s2 * (1.0 - lfo * 0.4) * (0.45 / len(freqs))
        # low pulse
        beat = 60.0 / pulse_bpm
        pulse = np.zeros(n)
        for b in np.arange(0, dur, beat):
            nn = n_of(0.28)
            th = sweep_tone(72, 42, 0.28, 0.075, 0.25, 0.004, 0.5)
            mix_into(pulse, th, b, 0.5)
            if int(round(b / beat)) % 4 == 2:
                mix_into(pulse, noise_burst(3000, 7000, 0.05, 0.012, 0.25) * 0.10, b + beat * 0.5, 1.0)
        # airy noise bed
        air = spectral_filter(noise(n), 220, 1600, 0.4) * 0.06 * (0.7 + 0.3 * np.sin(2 * np.pi * 0.05 * t))
        left = left + pulse + air
        right = right + pulse * 0.95 + np.roll(air, 991)
        # gentle high shimmer
        shim = np.sin(2 * np.pi * 1318.5 * t) * (0.5 + 0.5 * np.sin(2 * np.pi * 0.045 * t)) * 0.015 * brightness / 0.35
        left += shim
        right -= shim
        # seamless-ish loop: crossfade end into start
        fade = n_of(1.5)
        env = np.ones(n)
        env[:fade] = np.linspace(0, 1, fade)
        env[-fade:] = np.linspace(1, 0, fade)
        left *= env
        right *= env
        stereo = np.stack([left, right], axis=1)
        save(name, stereo, "Music", peak=0.75, stereo=True)

    pad_loop(16.0, [55.0, 82.4, 110.0, 164.8, 196.0], 84, 101, "bgm_menu", 0.45)
    pad_loop(16.0, [49.0, 73.4, 98.0, 146.8, 220.0, 293.7], 104, 202, "bgm_arena", 0.7)


if __name__ == "__main__":
    make_weapon_sounds()
    make_aux()
    make_music()
    print("Generated audio in", ROOT)
