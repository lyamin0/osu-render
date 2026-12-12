import sys
import json
import rosu_pp_py as rosu

def main():
    args = sys.argv[1:]
    if not args:
        print(json.dumps({"error": "usage: rosu_oracle.py <osu_path> [mods_int]"}))
        return
    path = args[0]
    mods = int(args[1]) if len(args) > 1 else 0
    c300 = int(args[2]) if len(args) > 2 else None
    c100 = int(args[3]) if len(args) > 3 else 0
    c50 = int(args[4]) if len(args) > 4 else 0
    cmiss = int(args[5]) if len(args) > 5 else 0
    combo = int(args[6]) if len(args) > 6 else None

    bmap = rosu.Beatmap(path=path)
    diff = rosu.Difficulty(mods=mods, lazer=False)
    attrs = diff.calculate(bmap)

    perf = rosu.Performance(mods=mods, lazer=False)
    if c300 is not None:
        perf.set_n300(c300)
        perf.set_n100(c100)
        perf.set_n50(c50)
        perf.set_misses(cmiss)
        if combo is not None:
            perf.set_combo(combo)
    pattrs = perf.calculate(attrs)

    print(json.dumps({
        "stars": attrs.stars,
        "max_combo": attrs.max_combo,
        "aim": attrs.aim,
        "speed": attrs.speed,
        "flashlight": attrs.flashlight,
        "slider_factor": attrs.slider_factor,
        "n_circles": attrs.n_circles,
        "n_sliders": attrs.n_sliders,
        "n_spinners": attrs.n_spinners,
        "pp": pattrs.pp,
        "pp_aim": pattrs.pp_aim,
        "pp_speed": pattrs.pp_speed,
        "pp_acc": pattrs.pp_accuracy,
        "pp_fl": pattrs.pp_flashlight,
    }))

if __name__ == "__main__":
    main()
