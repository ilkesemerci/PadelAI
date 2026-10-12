import os
import time
import numpy as np
import torch
from torch.utils.tensorboard import SummaryWriter

from network import ActorCritic
from buffer import RolloutBuffer
from ppo import PPO
from normalizer import RunningMeanStd
from unity_env import UnityMultiAgentEnv

# ---------------- settings ----------------
RUN_NAME = "padel_sanity_01"
TIME_SCALE = 20.0          # 20x real time; use 1.0 to watch at normal speed
NUM_STEPS = 256            # decisions per agent per rollout -> 4 x 256 = 1024 experiences
TOTAL_ENV_STEPS = 10_000   # decisions per agent in total (~240k experiences, ~8-10 min)
GAMMA = 0.99               # padel needs a longer horizon than Pendulum
GAE_LAMBDA = 0.95
LR = 3e-4
UPDATE_EPOCHS = 10
MINIBATCH_SIZE = 64
REWARD_SCALE = 0.1
CHECKPOINT_EVERY = 20      # iterations
SEED = 1


def save_checkpoint(path, net, ppo, obs_rms, iteration, env_steps):
    torch.save({
        "net": net.state_dict(),
        "optimizer": ppo.optimizer.state_dict(),
        "obs_rms": obs_rms.state_dict(),
        "iteration": iteration,
        "env_steps": env_steps,
    }, path)


def main():
    torch.manual_seed(SEED)
    np.random.seed(SEED)

    run_dir = os.path.join("runs", RUN_NAME)
    os.makedirs(run_dir, exist_ok=True)
    writer = SummaryWriter(run_dir)

    env = UnityMultiAgentEnv(time_scale=TIME_SCALE, seed=SEED)
    n, obs_dim, act_dim = env.num_agents, env.obs_dim, env.act_dim

    net = ActorCritic(obs_dim, act_dim)
    ppo = PPO(net, lr=LR, update_epochs=UPDATE_EPOCHS, minibatch_size=MINIBATCH_SIZE)
    buf = RolloutBuffer(NUM_STEPS, n, obs_dim, act_dim, gamma=GAMMA, gae_lambda=GAE_LAMBDA)
    obs_rms = RunningMeanStd(shape=(obs_dim,))

    raw_obs = env.reset()
    obs_rms.update(raw_obs)
    obs = obs_rms.normalize(raw_obs)

    num_iterations = TOTAL_ENV_STEPS // NUM_STEPS
    env_steps = 0
    iteration = 0
    start = time.time()

    try:
        for iteration in range(1, num_iterations + 1):
            lr_now = (1.0 - (iteration - 1) / num_iterations) * LR
            ppo.optimizer.param_groups[0]["lr"] = lr_now

            # ---------- 1. PLAY ----------
            buf.reset()
            for t in range(NUM_STEPS):
                obs_t = torch.as_tensor(obs, dtype=torch.float32)
                with torch.no_grad():
                    action, log_prob, _, value = net.get_action_and_value(obs_t)

                env_action = np.clip(action.numpy(), -1.0, 1.0)   # clip only what Unity receives
                raw_next, rewards, terminated, truncated, raw_final = env.step(env_action)
                env_steps += 1
                rewards = rewards * REWARD_SCALE

                # Time-limit cut (MaxStep): add the critic's estimate of the missing future
                if truncated.any():
                    final_norm = obs_rms.normalize(raw_final)
                    with torch.no_grad():
                        v_final = net.get_value(torch.as_tensor(final_norm, dtype=torch.float32)).numpy()
                    rewards = rewards + GAMMA * v_final * (truncated & ~terminated)

                dones = (terminated | truncated).astype(np.float32)
                buf.add(obs_t, action, log_prob, rewards, dones, value)

                obs_rms.update(raw_next)
                obs = obs_rms.normalize(raw_next)

            # ---------- 2. EVALUATE ----------
            with torch.no_grad():
                last_value = net.get_value(torch.as_tensor(obs, dtype=torch.float32))
            buf.compute_advantages(last_value)

            # ---------- 3. IMPROVE ----------
            s = ppo.update(buf)

            # ---------- logging ----------
            episodes = env.pop_finished_episodes()
            sps = env_steps / (time.time() - start)
            for k, v in s.items():
                writer.add_scalar(f"losses/{k}", v, env_steps)
            writer.add_scalar("charts/learning_rate", lr_now, env_steps)
            writer.add_scalar("charts/std", net.actor_logstd.exp().mean().item(), env_steps)
            writer.add_scalar("charts/steps_per_second", sps, env_steps)

            if episodes:
                ret = float(np.mean([e[0] for e in episodes]))
                length = float(np.mean([e[1] for e in episodes]))
                writer.add_scalar("charts/episode_return", ret, env_steps)
                writer.add_scalar("charts/episode_length", length, env_steps)
            else:
                ret = length = float("nan")

            print(f"iter {iteration:4d}/{num_iterations} | steps {env_steps:6d} | eps {len(episodes):3d} | "
                  f"return {ret:7.1f} | length {length:6.1f} | kl {s['approx_kl']:.4f} | "
                  f"expl_var {s['explained_var']:.2f} | std {net.actor_logstd.exp().mean().item():.3f} | "
                  f"{sps:4.0f} sps")

            if iteration % CHECKPOINT_EVERY == 0:
                save_checkpoint(os.path.join(run_dir, f"checkpoint_{env_steps}.pt"),
                                net, ppo, obs_rms, iteration, env_steps)

    except KeyboardInterrupt:
        print("\nStopped by user (Ctrl+C).")
    finally:
        save_checkpoint(os.path.join(run_dir, "final.pt"), net, ppo, obs_rms, iteration, env_steps)
        print(f"Saved {run_dir}/final.pt")
        writer.close()
        try:
            env.close()
        except Exception:
            pass


if __name__ == "__main__":
    main()