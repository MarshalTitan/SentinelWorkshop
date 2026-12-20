// One finite solve or validation per process. All inputs are numbers or lists
// of canonical (carpenter) action IDs. No macros, paths or network input.
use raphael_sim::{Action, ActionMask, Condition, Settings, SimulationState};
use raphael_solver::{AtomicFlag, MacroSolver, SolverSettings};
use strum::IntoEnumIterator;

fn ids(csv: &str) -> Result<Vec<Action>, &'static str> {
    csv.split(',').map(|v| {
        let n = v.parse::<u32>().map_err(|_| "invalid-id")?;
        Action::iter().find(|a| a.action_id() == n).ok_or("unknown-action")
    }).collect()
}

fn run() -> Result<(), &'static str> {
    let args = std::env::args().skip(1).collect::<Vec<_>>();
    if args.len() != 11 { return Err("format"); }
    let n = |idx:usize| args[idx].parse::<u16>().map_err(|_| "invalid-number");
    let mut allowed = ActionMask::none();
    for action in ids(&args[9])? {
        // Do not spend specialist resources or require a favorable condition.
        match action {
            Action::RapidSynthesis | Action::HastyTouch | Action::DaringTouch |
            Action::QuickInnovation | Action::StellarSteadyHand | Action::HeartAndSoul |
            Action::PreciseTouch | Action::TricksOfTheTrade | Action::IntensiveSynthesis => continue,
            _ => allowed = allowed.add(action)
        }
    }
    let full = n(1)?;
    let start = n(7)?;
    let target = n(8)?;
    let mut settings = Settings {
        max_progress: n(0)?, max_quality: full.saturating_sub(start), max_durability: n(2)?,
        base_progress: n(3)?, base_quality: n(4)?, job_level: n(5)?.try_into().map_err(|_| "level")?,
        max_cp: n(6)?, allowed_actions: allowed, adversarial: true, backload_progress: false,
        stellar_steady_hand_charges: 0
    };
    if start > full || target > full || settings.max_progress == 0 || settings.base_progress == 0
        || settings.max_durability == 0 || settings.job_level == 0 || !allowed.has(Action::BasicSynthesis)
    {return Err("invalid-stats");}
    let automatic = args[10] == "0";
    let mut actions = if automatic {
        let mut input = settings;
        input.max_quality = target.saturating_sub(start);
        let options = SolverSettings { simulator_settings: input, allow_non_max_quality_solutions: true };
        let mut solver = MacroSolver::new(options, Box::new(|_| {}), Box::new(|_| {}), AtomicFlag::new());
        solver.solve().map_err(|_| "no-solution")?
    } else { ids(&args[10])? };
    if actions.is_empty() || actions.len() > 80 {return Err("length");}

    // Re-simulate *all* rotations against the full recipe, independent of solve target.
    let mut step = SimulationState::new(&settings);
    let mut trace = Vec::new();
    let mut seconds = 0u16;
    // Raphael can tie a hybrid action with a pure synthesis at the quality cap.
    // For automatic plans only, prefer a proven one-step finish, cheapest first.
    // Keep the original suffix whenever progress needs more than one action.
    while trace.len() < actions.len() {
        if automatic && full > 0 && step.quality >= settings.max_quality {
            for finish in [Action::BasicSynthesis, Action::CarefulSynthesis, Action::Groundwork] {
                if let Ok(after) = step.use_action(finish, Condition::Normal, &settings) {
                    if after.progress >= settings.max_progress {
                        actions.truncate(trace.len());
                        actions.push(finish);
                        break;
                    }
                }
            }
        }
        let action = actions[trace.len()];
        step = step.use_action(action, Condition::Normal, &settings).map_err(|_| "invalid-step")?;
        seconds += u16::from(action.time_cost());
        trace.push(format!("{}:{}:{}:{}",action.action_id(),step.progress,step.durability,step.cp));
    }
    if step.progress < settings.max_progress {return Err("incomplete");}
    settings.adversarial = false;
    let normal = SimulationState::from_macro(&settings, &actions).map_err(|_| "invalid-normal")?;
    let q = |gain:u16| full.min(start.saturating_add(gain));
    println!("SW1 {} {} {} {}", q(step.quality), q(normal.quality), seconds, trace.join(","));
    Ok(())
}

fn main() {
    if let Err(message) = run() {
        println!("ERR {message}");
        std::process::exit(2);
    }
}
